using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Picvium.App.Localization;
using Picvium.Core.Imaging;
using Picvium.Core.Viewing;
using Picvium.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;

namespace Picvium.App;

/// <summary>Runs the AI upscale of the shown image (the main window binds the file, page and edit steps).</summary>
internal delegate Task<UpscaledImage> AiUpscaleRunner(UpscaleModel model, int scale, IProgress<UpscaleProgress> progress,
    CancellationToken token);

/// <summary>
/// ai.upscale (T5A-03, D-077): model, scale, expected size and limits, GPU state, progress with cancellation, a 100% before /
/// after comparison and saving as a new file. A separate tool from edit.resize: its own engine, options and wording
/// (MASTER_SPEC [4.7]). The source file is never changed. Returns the saved path, or null.
/// </summary>
internal sealed class AiUpscaleWindow : Window
{
    /// <summary>Side of the comparison crops in image pixels, shown at 100% (one image pixel per device pixel).</summary>
    internal const int CompareSide = 256;

    private readonly string _sourcePath;
    private string? _protectedOriginal;
    private readonly ImagePixelSize _sourceSize;
    private readonly AiUpscaleSupport _support;
    private readonly AiUpscaleRunner _run;
    private readonly Func<SaveFormatInfo, int> _quality;
    private readonly ImageSaveOptions _encoding;
    private readonly RadioButton _photo, _illustration;
    private readonly RadioButton[] _scales;
    private readonly TextBlock _size, _device, _status;
    private readonly ProgressBar _progress;
    private readonly Border _beforeBox, _afterBox;
    private readonly Image _before, _after;
    private readonly Control _compare;
    private readonly Button _start, _save, _close;
    private VulkanStatus? _vulkan;
    private CancellationTokenSource? _running;
    private UpscaledImage? _result;
    private bool _saving, _closed;
    private CancellationTokenSource? _saveCancellation;

    private AiUpscaleWindow(string sourcePath, ImagePixelSize sourceSize, AiUpscaleSupport support, Task<VulkanStatus> vulkan,
        AiUpscaleRunner run, Func<SaveFormatInfo, int> quality, ImageSaveOptions? encoding = null)
    {
        _sourcePath = sourcePath;
        _encoding = encoding ?? new();
        _sourceSize = sourceSize;
        _support = support;
        _run = run;
        _quality = quality;
        Name = "AiUpscaleWindow";
        Icon = WindowIcons.AiUpscale;
        Title = L.T("upscale.title");
        Width = 600;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));

        _photo = Choice("UpscaleModelPhoto", "model", L.T("upscale.model.photo"), L.T("upscale.model.photoHint"), true);
        _illustration = Choice("UpscaleModelIllustration", "model", L.T("upscale.model.illustration"), L.T("upscale.model.illustrationHint"), false);
        _scales = UpscalePlan.Scales.Select(scale => new RadioButton
        {
            Name = $"UpscaleScale{scale}", GroupName = "scale", Content = $"{scale}×", IsChecked = scale == 4, MinWidth = 64,
        }).ToArray();
        foreach (var choice in _scales.Append(_photo).Append(_illustration))
            choice.IsCheckedChanged += (_, _) => { if (choice.IsChecked == true) OptionsChanged(); };
        _size = Text("UpscaleSize");
        _device = Text("UpscaleDevice");
        _status = Text("UpscaleStatus");
        _progress = new ProgressBar { Name = "UpscaleProgress", Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
        _before = new Image { Name = "UpscaleBefore", Stretch = Stretch.None };
        _after = new Image { Name = "UpscaleAfter", Stretch = Stretch.None };
        _beforeBox = Frame(_before);
        _afterBox = Frame(_after);
        _compare = new Grid
        {
            Name = "UpscaleCompare", IsVisible = false, ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 12, RowSpacing = 4,
            Children = { Caption(L.T("upscale.before"), 0), Caption(L.T("upscale.after"), 1), At(_beforeBox, 1, 0), At(_afterBox, 1, 1) },
        };
        _start = new Button { Name = "UpscaleStart", Content = L.T("upscale.start"), MinWidth = 96, IsDefault = true };
        _save = new Button { Name = "UpscaleSave", Content = L.T("upscale.save"), MinWidth = 96 };
        _close = new Button { Name = "UpscaleClose", MinWidth = 88 };
        _start.Click += async (_, _) => await StartAsync();
        _save.Click += async (_, _) => await PickAndSaveAsync();
        _close.Click += (_, _) => CloseOrCancel();

        var intro = Text("UpscaleIntro");
        intro.Text = L.T("upscale.intro");
        intro.Opacity = 0.8;
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                intro,
                Section(L.T("upscale.model"), new StackPanel { Spacing = 6, Children = { _photo, _illustration } }),
                Section(L.T("upscale.scale"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _scales[0], _scales[1], _scales[2] } }),
                _size,
                _device,
                _progress,
                _status,
                _compare,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _start, _save, _close } },
            },
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CloseOrCancel();
        };
        Closing += (_, e) =>
        {
            if (_saving) e.Cancel = true; // the encoder is writing the new file
            else _running?.Cancel();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _saveCancellation?.Cancel();
            DiscardResult();
        };
        Opened += async (_, _) =>
        {
            try { _vulkan = await vulkan; }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { _vulkan = new VulkanStatus(VulkanSupport.Unknown, VulkanIssue.NotChecked, []); }
            if (!_closed) UpdateState();
        };
        UpdateState();
    }

    public static Task<string?> ShowAsync(Window owner, string sourcePath, ImagePixelSize sourceSize, AiUpscaleSupport support,
        Task<VulkanStatus> vulkan, AiUpscaleRunner run, Func<SaveFormatInfo, int> quality, ImageSaveOptions? encoding = null,
        string? protectedOriginal = null)
    {
        var window = new AiUpscaleWindow(sourcePath, sourceSize, support, vulkan, run, quality, encoding)
            { _protectedOriginal = protectedOriginal };
        EditorAppearance.Inherit(window, owner);
        return window.ShowDialog<string?>(owner);
    }

    private UpscaleModel Model => _illustration.IsChecked == true ? UpscaleModel.Illustration : UpscaleModel.Photo;

    private int Scale => UpscalePlan.Scales[Array.FindIndex(_scales, s => s.IsChecked == true) is var i and >= 0 ? i : 1];

    private UpscalePlan? Plan => UpscalePlan.Create(_sourceSize, Scale);

    private bool Blocked => _support != AiUpscaleSupport.Available || _vulkan?.BlocksAiUpscale == true;

    private void UpdateState()
    {
        var running = _running is not null;
        var plan = Plan;
        _size.Text = plan is null ? L.T("upscale.tooLarge")
            : L.F("upscale.size", ImageInfoText.Dimensions(_sourceSize), ImageInfoText.Dimensions(plan.Output));
        Warn(_size, plan is null);
        _device.Text = DeviceText();
        Warn(_device, Blocked);
        _start.IsEnabled = !running && !_saving && _result is null && plan is not null && !Blocked;
        _save.IsEnabled = !running && !_saving && _result is not null;
        _close.Content = running ? L.T("common.cancel") : L.T("common.close");
        _close.IsEnabled = !_saving;
        foreach (var choice in _scales.Append(_photo).Append(_illustration)) choice.IsEnabled = !running && !_saving;
    }

    private string DeviceText() => _support switch
    {
        AiUpscaleSupport.Available => _vulkan switch
        {
            null => L.T("upscale.gpu.checking"),
            { Support: VulkanSupport.Available } found => L.F("upscale.gpu.found", string.Join(", ", found.Devices)),
            { Issue: VulkanIssue.NoLoader } => L.T("upscale.gpu.noLoader"),
            { Issue: VulkanIssue.NoInstance } => L.T("upscale.gpu.noInstance"),
            { Issue: VulkanIssue.NoDevice } => L.T("upscale.gpu.noDevice"),
            { Issue: VulkanIssue.CpuOnly } => L.T("upscale.gpu.cpuOnly"),
            _ => L.T("upscale.gpu.unknown"),
        },
        _ => SupportText(_support),
    };

    private static string SupportText(AiUpscaleSupport support) => support switch
    {
        AiUpscaleSupport.EngineMissing => L.T("upscale.engineMissing"),
        AiUpscaleSupport.PathTooLong => L.T("upscale.pathTooLong"),
        AiUpscaleSupport.RuntimeMissing => L.T("upscale.runtimeMissing"),
        _ => L.T("upscale.unsupported"),
    };

    private static string FailureText(UpscaleException error) => error.Failure switch
    {
        UpscaleFailure.Unavailable => SupportText(error.Support),
        UpscaleFailure.TooLarge => L.T("upscale.tooLarge"),
        UpscaleFailure.RuntimeMissing => L.T("upscale.runtimeMissing"),
        UpscaleFailure.OutOfMemory => L.T("upscale.failed.memory"),
        UpscaleFailure.DamagedOutput => L.T("upscale.failed.damaged"),
        _ => L.T("upscale.failed.engine"),
    };

    private void OptionsChanged()
    {
        if (_running is not null) return;
        DiscardResult();
        _status.Text = "";
        UpdateState();
    }

    private async Task StartAsync()
    {
        if (!_start.IsEnabled) return;
        DiscardResult();
        using var cancel = new CancellationTokenSource();
        _running = cancel;
        _progress.IsVisible = true;
        _progress.IsIndeterminate = true;
        _status.Text = L.T("upscale.stage.preparing");
        Warn(_status, false);
        UpdateState();
        UpscaledImage? ownedResult = null;
        try
        {
            var result = await _run(Model, Scale, new Progress<UpscaleProgress>(ShowProgress), cancel.Token);
            ownedResult = result;
            if (_closed || cancel.IsCancellationRequested)
            {
                cancel.Token.ThrowIfCancellationRequested();
                return;
            }
            _status.Text = L.F("upscale.done", ImageInfoText.Dimensions(result.Size),
                result.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture),
                result.Devices.Count > 0 ? string.Join(", ", result.Devices) : "-");
            await ShowCompareAsync(result, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (_closed) return;
            _result = result;
            ownedResult = null; // the window owns it only after the worker finished reading it
        }
        catch (OperationCanceledException) { _status.Text = L.T("upscale.cancelled"); }
        catch (UpscaleException ex)
        {
            System.Diagnostics.Trace.TraceError($"AI upscale failed: {ex.Failure}: {ex.Message}\n{ex.EngineLog}");
            _status.Text = FailureText(ex);
            Warn(_status, true);
        }
        catch (ImageDecodeException ex)
        {
            System.Diagnostics.Trace.TraceError($"AI upscale could not decode the source: {ex}");
            _status.Text = L.T("upscale.failed.decode");
            Warn(_status, true);
        }
        finally
        {
            ownedResult?.Dispose();
            _running = null;
            _progress.IsVisible = false;
            if (!_closed) UpdateState();
        }
    }

    private void ShowProgress(UpscaleProgress progress)
    {
        if (_running is null || _closed) return; // a late report after the run ended
        _progress.IsIndeterminate = progress.Fraction is null;
        if (progress.Fraction is { } fraction) _progress.Value = fraction;
        _status.Text = progress.Stage switch
        {
            UpscaleStage.Inferring => L.F("upscale.stage.inferring", progress.Step, progress.Steps,
                Math.Round((progress.Fraction ?? 0) * 100).ToString("0", CultureInfo.CurrentCulture)),
            UpscaleStage.Finishing => L.T("upscale.stage.finishing"),
            _ => L.T("upscale.stage.preparing"),
        };
    }

    private async Task ShowCompareAsync(UpscaledImage result, CancellationToken token)
    {
        try
        {
            var (before, after, size) = await Task.Run(() => result.CompareCrop(CompareSide, token), token);
            if (_closed || token.IsCancellationRequested) return;
            // One image pixel per device pixel: the comparison is at 100%.
            var scaling = RenderScaling;
            _before.Source = Bitmap(before, size, scaling);
            _after.Source = Bitmap(after, size, scaling);
            _beforeBox.Width = _afterBox.Width = CompareSide / scaling + 2;
            _beforeBox.Height = _afterBox.Height = CompareSide / scaling + 2;
            _compare.IsVisible = true;
        }
        catch (ObjectDisposedException) { }
    }

    private static WriteableBitmap Bitmap(byte[] bgra, ImagePixelSize size, double scaling)
    {
        var bitmap = new WriteableBitmap(new PixelSize(size.Width, size.Height), new Vector(96 * scaling, 96 * scaling),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var buffer = bitmap.Lock();
        var row = size.Width * 4;
        for (var y = 0; y < size.Height; y++)
            Marshal.Copy(bgra, y * row, buffer.Address + (nint)y * buffer.RowBytes, row);
        return bitmap;
    }

    private void DiscardResult()
    {
        _result?.Dispose();
        _result = null;
        _compare.IsVisible = false;
        foreach (var image in new[] { _before, _after })
        {
            (image.Source as IDisposable)?.Dispose();
            image.Source = null;
        }
    }

    private void CloseOrCancel()
    {
        if (_saving) return;
        if (_running is { } running) running.Cancel();
        else Close(null);
    }

    private async Task PickAndSaveAsync()
    {
        if (_result is not { } result || !_save.IsEnabled) return;
        var png = ImageEncoder.ForExtension("png")!;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("upscale.saveTitle"),
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(_sourcePath)}_upscaled_{result.Plan.Scale}x.{png.Extension}",
            DefaultExtension = png.Extension,
            FileTypeChoices = ImageEncoder.Formats.OrderBy(f => f == png ? 0 : 1)
                .Select(f => new FilePickerFileType(f.Name) { Patterns = f.Extensions.Select(e => "*." + e).ToArray() }).ToList(),
            ShowOverwritePrompt = true,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(_sourcePath)!),
        });
        if (file?.TryGetLocalPath() is { } target) await SaveToAsync(target);
    }

    /// <summary>Encodes the result to <paramref name="target"/> (format from the extension) and closes with that path.</summary>
    internal async Task<bool> SaveToAsync(string target)
    {
        if (_closed || _result is not { } result || _running is not null || _saving) return false;
        target = Path.GetFullPath(target);
        var name = Path.GetFileName(target);
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        if (_protectedOriginal is not null && comparer.Equals(target, Path.GetFullPath(_protectedOriginal)))
        {
            _status.Text = L.T("save.keepSource");
            Warn(_status, true);
            return false;
        }
        if (ImageEncoder.ForExtension(Path.GetExtension(target)) is not { } format)
        {
            _status.Text = L.F("save.unsupported", name);
            return false;
        }
        using var cancellation = new CancellationTokenSource();
        _saveCancellation = cancellation;
        _saving = true;
        _result = null; // the save owns the native image until its worker has finished reading it
        UpdateState();
        try
        {
            if (comparer.Equals(target, Path.GetFullPath(_sourcePath)) && await ChoiceDialog.ShowAsync(this, L.T("save.overwriteTitle"),
                    L.F("save.overwriteMessage", name), [L.T("save.overwrite"), L.T("common.cancel")], 1, 1) != 0)
                return false;
            cancellation.Token.ThrowIfCancellationRequested();
            _status.Text = L.F("save.saving", name);
            Warn(_status, false);
            await ImageEncoder.SaveAsync(result, target, format, _quality(format), cancellation.Token, _encoding);
            cancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is ImageDecodeException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            System.Diagnostics.Trace.TraceError($"Saving the AI upscale result {target} failed: {ex}");
            if (!_closed)
            {
                _status.Text = L.F("save.failed", name, ex.Message);
                Warn(_status, true);
            }
            return false;
        }
        finally
        {
            _saving = false;
            _saveCancellation = null;
            if (_closed) result.Dispose();
            else { _result = result; UpdateState(); }
        }
        Close(target);
        return true;
    }

    private static TextBlock Text(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };

    private void Warn(TextBlock text, bool warning)
    {
        if (warning) text.Foreground = Brushes.Firebrick;
        else text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
    }

    private static RadioButton Choice(string name, string group, string title, string hint, bool isChecked) => new()
    {
        Name = name, GroupName = group, IsChecked = isChecked,
        Content = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = hint, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap },
            },
        },
    };

    private static Control Section(string title, Control body) => new StackPanel
    {
        Spacing = 6,
        Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold }, body },
    };

    private Border Frame(Image image)
    {
        var frame = new Border { BorderThickness = new Thickness(1), Child = image, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left };
        frame.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Border"));
        return frame;
    }

    private static TextBlock Caption(string text, int column)
    {
        var caption = new TextBlock { Text = text, FontSize = 12, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(caption, column);
        return caption;
    }

    private static Control At(Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        return control;
    }
}
