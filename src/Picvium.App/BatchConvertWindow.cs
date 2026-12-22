using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Batch;
using Picvium.Imaging;
using Picvium.Imaging.Batch;

namespace Picvium.App;

/// <summary>batch.convert: original files to new static files with one cancellable worker and per-file results.</summary>
internal sealed partial class BatchConvertWindow : Window
{
    private readonly List<string> _sources = [];
    private readonly ListBox _files;
    private readonly ComboBox _format;
    private readonly NumericUpDown _quality;
    private readonly TextBox _output;
    private readonly TextBlock _qualityLabel;
    private readonly Grid _form;
    private readonly TextBlock _preview, _policy, _warning, _status, _current, _detail;
    private readonly ProgressBar _progress;
    private readonly Button _add, _remove, _start, _close, _openOutput;
    private BatchPlan? _plan;
    private BatchProgress? _latest;
    private BatchResult? _result;
    private CancellationTokenSource? _running;
    private bool _picker, _closed, _error;
    private sealed record Row(string Source, string Target, BatchFileResult? Result, BatchReason SkipReason);

    internal BatchConvertWindow(IEnumerable<string> sources, Func<SaveFormatInfo, int> qualityDefault, Picvium.Core.Imaging.ImageSaveOptions? encoding = null)
    {
        Name = "BatchConvertWindow";
        _job = _job with { Run = _job.Run with { Encoding = encoding ?? new() } };
        Loc.SetKey(this, "batch.title");
        Width = 600; Height = 480; MinWidth = 560; MinHeight = 440;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        _add = Button("BatchAdd", "batch.add");
        _remove = Button("BatchRemove", "batch.remove");
        _files = new ListBox
        {
            Name = "BatchFiles", MinHeight = 64, SelectionMode = SelectionMode.Multiple,
            ItemTemplate = new FuncDataTemplate<Row>((row, _) =>
            {
                var text = new TextBlock { Text = row is null ? "" : RowText(row), TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center };
                if (row is not null) ToolTip.SetTip(text, RowDetail(row));
                return text;
            }),
        };
        _files.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        { Setters = { new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } });
        ScrollViewer.SetHorizontalScrollBarVisibility(_files, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _files.SelectionChanged += (_, _) => { UpdateSelection(); UpdateControls(); };
        _add.Click += async (_, _) => await PickFilesAsync();
        _remove.Click += (_, _) => RemoveSelected();
        _files.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Delete || !_remove.IsEnabled) return;
            e.Handled = true; RemoveSelected();
        };
        _format = new ComboBox
        {
            Name = "BatchFormat", ItemsSource = ImageEncoder.Formats, SelectedIndex = 1,
            ItemTemplate = new FuncDataTemplate<SaveFormatInfo>((f, _) => new TextBlock { Text = f?.Name }),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _quality = new NumericUpDown { Name = "BatchQuality", Minimum = 1, Maximum = 100, Value = 90, FormatString = "0",
            MinWidth = 100 };
        _qualityLabel = Label("batch.quality");
        _output = Input("BatchOutput", "batch.output");
        var browse = Button("BatchBrowse", "batch.browse");
        browse.Click += async (_, _) => await PickOutputAsync();
        var outputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { _output, At(browse, 0, 1) } };
        _form = new Grid
        {
            Name = "BatchOptions", ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8,
            RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 8,
            Children =
            {
                At(Label("batch.format"), 0, 0), At(_format, 0, 1), At(_qualityLabel, 0, 2), At(_quality, 0, 3),
                At(Label("batch.output"), 1, 0), At(outputRow, 1, 1),
            },
        };
        Grid.SetColumnSpan(outputRow, 3);
        _preview = Text("BatchPreview"); _policy = Text("BatchPolicy"); _warning = Text("BatchWarning"); _status = Text("BatchStatus");
        _current = Text("BatchCurrent"); _detail = Text("BatchDetail");
        _current.TextTrimming = TextTrimming.CharacterEllipsis;
        _current.TextWrapping = TextWrapping.NoWrap;
        _progress = new ProgressBar { Name = "BatchProgress", Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
        _start = Button("BatchStart", "batch.start"); _close = Button("BatchClose", "common.close");
        _openOutput = Button("BatchOpenOutput", "batch.openOutput"); _openOutput.IsVisible = false;
        _openOutput.Click += async (_, _) => await OpenOutputAsync();
        _start.IsDefault = true;
        _start.Click += async (_, _) => await StartAsync();
        _close.Click += (_, _) => CloseOrCancel();
        Content = new Grid
        {
            Name = "BatchLayout", Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto,Auto"), RowSpacing = 8,
            Children =
            {
                BuildBatchAdvancedButtons(),
                At(_files, 1, 0), At(_form, 2, 0),
                At(new StackPanel { Spacing = 4, Children = { _preview, _policy, _warning } }, 3, 0),
                At(new StackPanel { Spacing = 4, Children = { _progress, _status, _current, _detail } }, 4, 0),
                At(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { _openOutput, _start, _close } }, 5, 0),
            },
        };
        _format.SelectionChanged += (_, _) => { _quality.Value = qualityDefault(Format); Changed(); };
        _output.TextChanged += (_, _) => Changed();
        _quality.ValueChanged += (_, _) => Changed();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseOrCancel(); } };
        Closing += (_, e) =>
        {
            if (_running is not null) { e.Cancel = true; _running.Cancel(); UpdateStatus(); UpdateControls(); }
            else if (_picker) { e.Cancel = true; _scanRequest?.Cancel(); UpdateControls(); }
        };
        Closed += (_, _) => { _closed = true; _planRequest?.Cancel(); _scanRequest?.Cancel(); Strings.Instance.PropertyChanged -= LanguageChanged; };
        Strings.Instance.PropertyChanged += LanguageChanged;
        AcceptDroppedFiles();
        AddSources(sources);
    }

    private SaveFormatInfo Format => (SaveFormatInfo)_format.SelectedItem!;
    internal BatchResult? Result => _result;

    internal void AddSources(IEnumerable<string> sources, string? folderRoot = null)
    {
        var seen = new HashSet<string>(_sources, BatchPlan.PathComparer);
        var additions = new List<string>();
        try
        {
            foreach (var source in sources)
            {
                var full = Path.GetFullPath(source);
                if (!seen.Add(full)) continue;
                if (seen.Count > BatchPlan.MaximumFiles) { ReportInputError(L.F("batch.tooMany", BatchPlan.MaximumFiles)); return; }
                additions.Add(full);
            }
        }
        catch (ArgumentException) { ReportInputError(L.T("batch.invalid")); return; }
        _sources.AddRange(additions);
        if (folderRoot is not null)
            foreach (var added in additions) _folderRoots[added] = folderRoot;
        if (string.IsNullOrWhiteSpace(_output.Text) && _sources.Count > 0)
            _output.Text = Path.Combine(Path.GetDirectoryName(_sources[0])!, "converted");
        Changed();
    }

    private void RemoveSelected()
    {
        foreach (var row in _files.SelectedItems!.Cast<Row>().ToArray())
        {
            _sources.Remove(row.Source);
            _folderRoots.Remove(row.Source);
        }
        Changed();
    }

    private async Task OpenOutputAsync()
    {
        try { await DesktopShell.OpenFolder(this, Path.GetFullPath(_output.Text ?? "")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException
            or System.ComponentModel.Win32Exception)
        { ReportInputError(ex.Message); }
    }

    private void ReportInputError(string message)
    {
        _status.Text = message;
        _status.IsVisible = true;
    }

    private void Changed()
    {
        if (_running is not null || _closed) return;
        _result = null; _latest = null; _error = false;
        RefreshPlan(); RefreshRows(); UpdateStatus(); UpdateControls();
    }

    private void RefreshPlan() => RefreshAdvancedPlan();

    private void RefreshRows()
    {
        var completed = _result?.Files.ToDictionary(f => f.Item);
        _files.ItemsSource = _result is not null
            ? (_plan?.Items ?? []).Select(i => new Row(i.Source, i.Target, completed?.GetValueOrDefault(i), i.SkipReason)).ToArray()
            : _plan is { } plan ? plan.Items.Select(i => new Row(i.Source, i.Target, null, i.SkipReason)).ToArray()
            : _sources.Select(s => new Row(s, "", null, BatchReason.None)).ToArray();
        UpdateSelection();
    }

    private string RowText(Row row)
    {
        var state = row.Result is { } r ? L.T("batch.result." + r.Outcome.ToString().ToLowerInvariant())
            : _result is not null ? L.T("batch.result.unprocessed")
            : row.SkipReason != BatchReason.None ? L.T("batch.result.skipped") : "";
        return (state.Length > 0 ? state + " · " : "") + Path.GetFileName(row.Source)
            + (row.Target.Length > 0 ? " → " + Path.GetFileName(row.Target) : "");
    }

    private void UpdateSelection()
    {
        _detail.Text = _files.SelectedItem is Row row
            ? row.Result?.Reason is { } reason && reason != BatchReason.None ? L.T("batch.reason." + reason)
                : row.SkipReason != BatchReason.None ? L.T("batch.reason." + row.SkipReason) : "" : "";
        _detail.IsVisible = !string.IsNullOrEmpty(_detail.Text);
        ToolTip.SetTip(_detail, _files.SelectedItem is Row selected ? RowDetail(selected) : null);
    }

    private static string RowDetail(Row row) => row.Source + (row.Target.Length > 0 ? "\n→ " + row.Target : "")
        + (row.Result?.Reason is { } reason && reason != BatchReason.None ? "\n" + L.T("batch.reason." + reason)
            : row.SkipReason != BatchReason.None ? "\n" + L.T("batch.reason." + row.SkipReason) : "")
        + (row.Result?.Detail is { } detail ? "\n" + detail : "");

    private void UpdateControls()
    {
        var idle = _running is null && !_picker;
        _add.IsEnabled = idle; _remove.IsEnabled = idle && _files.SelectedItems?.Count > 0;
        if (_advanced is not null) _advanced.IsEnabled = idle;
        if (_addFolder is not null) _addFolder.IsEnabled = idle;
        _form.IsEnabled = idle; _quality.IsVisible = _qualityLabel.IsVisible = Format.HasQuality;
        _quality.IsEnabled = Format.HasQuality;
        // Any later change of the list or the folder clears the result, so the text still names the folder just written.
        _openOutput.IsVisible = idle && _result is { Succeeded: > 0 };
        _start.IsEnabled = idle && _plan is not null && (!Format.HasQuality || _quality.Value is >= 1 and <= 100);
        Loc.SetKey(_close, _running is null && _scanRequest is null ? "common.close" : "common.cancel");
        _close.IsEnabled = (_scanRequest is { IsCancellationRequested: false } || !_picker) && _running?.IsCancellationRequested != true;
    }

    private void UpdateStatus()
    {
        _progress.IsVisible = _latest is not null || _result is not null;
        _progress.Value = _result is { } result ? (result.Total - result.Unprocessed) / (double)result.Total
            : _latest is { } progress ? progress.Completed / (double)progress.Total : 0;
        _status.Text = _running?.IsCancellationRequested == true ? L.T("batch.cancelling")
            : _result is { } done ? L.T(done.Cancelled ? "batch.cancelled" : "batch.completed") + " · "
                + L.F("batch.summary", done.Succeeded, done.Failed, done.Skipped, done.Unprocessed)
            : _error ? L.T("batch.failed")
            : _latest is { } p ? L.F("batch.progress", p.Completed, p.Total, p.Succeeded, p.Failed, p.Skipped) : "";
        _current.Text = _running is not null && _latest?.CurrentSource is { } source ? L.F("batch.current", Path.GetFileName(source)) : "";
        _current.IsVisible = !string.IsNullOrEmpty(_current.Text);
        _status.IsVisible = !string.IsNullOrEmpty(_status.Text);
        ToolTip.SetTip(_current, _latest?.CurrentSource);
    }

    private async Task StartAsync()
    {
        if (_running is not null || _picker || _plan is not { } plan || !_start.IsEnabled) return;
        using var cancellation = new CancellationTokenSource();
        _running = cancellation; _result = null; _error = false;
        _latest = new BatchProgress(plan.Items.Count, 0, 0, 0, 0, null);
        RefreshRows(); UpdateControls(); UpdateStatus();
        var progress = new Progress<BatchProgress>(p =>
        {
            if (_running != cancellation || _closed) return;
            _latest = p; UpdateStatus();
        });
        try
        {
            if (_job.Run.AiScale > 0)
            {
                var gpu = await Picvium.Imaging.Platform.VulkanProbe.DetectAsync(cancellation.Token);
                if (gpu.BlocksAiUpscale) throw new InvalidOperationException(L.T("batch.aiUnavailable"));
            }
            _result = await BatchConverter.RunAsync(plan, Format, (int)(_quality.Value ?? 90), progress, cancellation.Token, _job.Run);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { _result = new(plan.Items.Count, [], true); }
        catch (Exception ex) { Trace.TraceError($"Batch convert failed: {ex}"); _error = true; }
        finally { _running = null; RefreshRows(); UpdateControls(); UpdateStatus(); }
    }

    private void CloseOrCancel()
    {
        if (_scanRequest is { } scan) { scan.Cancel(); UpdateControls(); }
        else if (_running is { } running) { running.Cancel(); UpdateStatus(); UpdateControls(); }
        else if (!_picker) Close();
    }

    private async Task PickFilesAsync()
    {
        _picker = true; UpdateControls();
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("batch.add"), AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType(L.T("picker.supported"))
                { Patterns = ImageFormats.All.Where(f => f.IsAvailable).SelectMany(f => f.Extensions).Select(e => "*." + e).ToArray() }, FilePickerFileTypes.All],
            });
            if (files.Count > 0) AddSources(files.Select(f => f.TryGetLocalPath()).OfType<string>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _error = true; UpdateStatus(); }
        finally { _picker = false; UpdateControls(); }
    }

    private async Task PickOutputAsync()
    {
        _picker = true; UpdateControls();
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("batch.output"), AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) _output.Text = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _error = true; UpdateStatus(); }
        finally { _picker = false; UpdateControls(); }
    }

    private void LanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_closed) return;
        if (_plan is null) RefreshPlan();
        else { _preview.Text = L.F("batch.preview", _plan.Items.Count); UpdateBatchWarnings(); }
        RefreshRows(); UpdateControls(); UpdateStatus();
    }
    private static Button Button(string name, string key)
    { var button = new Button { Name = name, MinWidth = 88 }; Loc.SetKey(button, key); return button; }
    private static TextBox Input(string name, string label)
    { var input = new TextBox { Name = name }; Loc.SetName(input, label); return input; }
    private static TextBlock Text(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Label(string key)
    { var text = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }; Loc.SetKey(text, key); return text; }
    private static T At<T>(T control, int row, int column) where T : Control
    { Grid.SetRow(control, row); Grid.SetColumn(control, column); return control; }
}
