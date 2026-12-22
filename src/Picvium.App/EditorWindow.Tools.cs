using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Imaging;
using Picvium.Imaging.Upscale;

namespace Picvium.App;

internal enum EditorTool { None, Crop, Resize, Rotate, Flip, Exposure, Brightness, Contrast, Gamma, Hue, Saturation, Lightness, WhiteBalance, Sharpen, BlackWhite, Levels, Vibrance, ToneCurve, Blur, Vignette, Straighten, ShadowsHighlights, Clarity, AutoEnhance, NoiseReduction, FilmGrain, RedEye, SpotRepair, Mosaic, RegionBlur, Annotation, Watermark, Canvas, Border, Eyedropper, Presets, AiUpscale }

internal partial class EditorWindow
{
    private EditorTool _tool;
    private bool _buildingTool;
    internal static string ToolKey(EditorTool tool) => "editor." + char.ToLowerInvariant(tool.ToString()[0]) + tool.ToString()[1..];

    private static Button EditorButton(string name, string key, Action action)
    {
        var text = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        Loc.SetKey(text, key);
        var button = new Button { Name = name, Content = text, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 34 };
        Loc.SetName(button, key);
        if (name == "EditorBackButton")
        {
            button.Classes.Add("editorBack");
            button.Content = null;
            text.Name = "EditorBackLabel";
            var arrow = new Avalonia.Controls.Shapes.Path
            {
                Name = "EditorBackArrow", Width = 12, Height = 12, Stretch = Avalonia.Media.Stretch.Uniform,
                Data = Avalonia.Media.Geometry.Parse("M9 4L3 10L9 16M3 10H17"), StrokeThickness = 1.5,
                StrokeLineCap = Avalonia.Media.PenLineCap.Round, StrokeJoin = Avalonia.Media.PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            };
            arrow.Classes.Add("editorBackIcon");
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("14,*"), ColumnSpacing = 8 };
            Grid.SetColumn(text, 1); text.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(arrow); content.Children.Add(text); button.Content = content;
        }
        if (name.StartsWith("EditorApply", StringComparison.Ordinal)) button.Classes.Add("primary");
        if (name == "EditorToolAiUpscale") button.Classes.Add("editorAiLink");
        button.Click += (_, _) => action();
        return button;
    }

    internal static readonly (string Key, EditorTool[] Tools)[] ToolGroups =
        [
            ("editor.geometry", [EditorTool.Crop, EditorTool.Resize, EditorTool.Rotate, EditorTool.Flip, EditorTool.Straighten]),
            ("editor.lighting", [EditorTool.Exposure, EditorTool.Brightness, EditorTool.Contrast, EditorTool.Gamma, EditorTool.Levels, EditorTool.ShadowsHighlights]),
            ("editor.color", [EditorTool.Hue, EditorTool.Saturation, EditorTool.Lightness, EditorTool.WhiteBalance, EditorTool.Vibrance, EditorTool.ToneCurve]),
            ("editor.detail", [EditorTool.Sharpen, EditorTool.Blur, EditorTool.NoiseReduction, EditorTool.Clarity]),
            ("editor.enhance", [EditorTool.AutoEnhance, EditorTool.RedEye, EditorTool.SpotRepair]),
            ("editor.effects", [EditorTool.BlackWhite, EditorTool.Vignette, EditorTool.FilmGrain, EditorTool.Mosaic, EditorTool.RegionBlur]),
            ("editor.decoration", [EditorTool.Annotation, EditorTool.Watermark, EditorTool.Canvas, EditorTool.Border, EditorTool.Eyedropper, EditorTool.Presets]),
            ("editor.ai", [EditorTool.AiUpscale]),
        ];

    private void BuildCatalog()
    {
        EditorCatalog.Children.Clear();
        foreach (var (key, tools) in ToolGroups)
        {
            var heading = new TextBlock { FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            Loc.SetKey(heading, key);
            var list = new StackPanel { Spacing = 4 };
            foreach (var tool in tools)
                list.Children.Add(EditorButton("EditorTool" + tool, ToolKey(tool), () => _ = SelectEditorToolAsync(tool)));
            EditorCatalog.Children.Add(new Expander { Header = heading, Content = list, IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
    }

    private async Task<bool> ResolveEditorDraftAsync()
    {
        if (!HasDraft && !HasPendingCrop) return true;
        var choice = await ChoiceDialog.ShowAsync(this, L.T("editor.title"), L.T("editor.pending"),
            [L.T("editor.apply"), L.T("edit.discard"), L.T("common.cancel")], 0, 2);
        if (choice == 2) return false;
        if (choice == 0)
        {
            if (HasDraft) await CommitEditorDraftAsync();
            if (HasPendingCrop) await CommitEditorCropAsync();
            if (HasDraft || HasPendingCrop) return false;
        }
        else { await CancelEditorDraftAsync(); CancelEditorCrop(); }
        return true;
    }

    private async Task SelectEditorToolAsync(EditorTool tool)
    {
        if (!Ready || !await ResolveEditorDraftAsync()) return;
        CancelEditorCrop();
        if (tool == EditorTool.AiUpscale) { await OpenEditorUpscaleAsync(); return; }
        _tool = tool;
        if (tool == EditorTool.BlackWhite) _effectDraft = ImageEdit.BlackWhite(new());
        if (tool == EditorTool.AutoEnhance) _effectDraft = ImageEdit.AutoEnhance(new(100));
        if (tool == EditorTool.Watermark) _effectDraft = ImageEdit.Watermark(new() { Color=_pickedColor ?? "#FFFFFF" });
        if (tool == EditorTool.Border) _effectDraft = ImageEdit.Border(new(10,_pickedColor ?? "#FFFFFF"));
        RefreshEditorTool(); EditorToolScroll.Offset = default;
        if (_effectDraft is not null) _ = PreviewEditorDraftAsync();
    }

    private void RefreshEditorTool()
    {
        if (_buildingTool || _closed) return;
        _buildingTool = true;
        try
        {
            EditorCatalog.IsVisible = _tool == EditorTool.None;
            EditorToolPanel.IsVisible = _tool != EditorTool.None;
            EditorToolPanel.Children.Clear();
            if (_tool == EditorTool.None) return;
            EditorToolPanel.Children.Add(EditorButton("EditorBackButton", "editor.back", () => _ = SelectEditorToolAsync(EditorTool.None)));
            var heading = new TextBlock { FontSize = 18, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            Loc.SetKey(heading, ToolKey(_tool));
            var title = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
            title.Children.Add(heading);
            var info = EditorToolInfo(_tool); Grid.SetColumn(info, 1); title.Children.Add(info);
            var selected = new Border { Name = "EditorSelectedTool", Child = title }; selected.Classes.Add("editorSelectedTool");
            EditorToolPanel.Children.Add(selected);
            switch (_tool)
            {
                case EditorTool.Annotation: BuildEditorAnnotationTool(); break;
                case EditorTool.Watermark: BuildEditorWatermarkTool(); break;
                case EditorTool.Canvas: BuildEditorCanvasTool(false); break;
                case EditorTool.Border: BuildEditorCanvasTool(true); break;
                case EditorTool.Eyedropper: BuildEditorEyedropperTool(); return;
                case EditorTool.Presets: BuildEditorPresetsTool(); break;
                case EditorTool.Crop: BuildEditorCropTool(); return;
                case EditorTool.Resize: BuildEditorResizeTool(); return;
                case EditorTool.Sharpen: BuildEditorSharpenTool(); break;
                case EditorTool.BlackWhite: BuildEditorBlackWhiteTool(); break;
                case EditorTool.Levels: BuildEditorLevelsTool(); break;
                case EditorTool.Vibrance: BuildEditorVibranceTool(); break;
                case EditorTool.ToneCurve: BuildEditorCurveTool(); break;
                case EditorTool.Blur: BuildEditorBlurTool(); break;
                case EditorTool.Vignette: BuildEditorVignetteTool(); break;
                case EditorTool.Straighten: BuildEditorStraightenTool(); break;
                case EditorTool.ShadowsHighlights: BuildEditorShadowsHighlightsTool(); break;
                case EditorTool.Clarity: BuildEditorClarityTool(); break;
                case EditorTool.AutoEnhance: BuildEditorAutoEnhanceTool(); break;
                case EditorTool.NoiseReduction: BuildEditorNoiseReductionTool(); break;
                case EditorTool.FilmGrain: BuildEditorFilmGrainTool(); break;
                case EditorTool.RedEye or EditorTool.SpotRepair: BuildEditorLocalTool(); break;
                case EditorTool.Mosaic or EditorTool.RegionBlur: BuildEditorRegionTool(); break;
                case EditorTool.Rotate:
                    AddStepButton("EditorRotateLeft", "editor.rotateLeft", ImageEdit.RotateLeft);
                    AddStepButton("EditorRotateRight", "editor.rotateRight", ImageEdit.RotateRight);
                    AddStepButton("EditorRotate180", "editor.rotate180", ImageEdit.Rotate180); return;
                case EditorTool.Flip:
                    AddStepButton("EditorFlipHorizontal", "editor.flipHorizontal", ImageEdit.FlipHorizontal);
                    AddStepButton("EditorFlipVertical", "editor.flipVertical", ImageEdit.FlipVertical); return;
                case EditorTool.Exposure: AddAdjustment("Exposure", "editor.exposure", -5, 5, 0, 0.1, () => _draft.Exposure, v => _draft = _draft with { Exposure = v }); break;
                case EditorTool.Brightness: AddAdjustment("Brightness", "editor.brightness", -100, 100, 0, 1, () => _draft.Brightness, v => _draft = _draft with { Brightness = v }); break;
                case EditorTool.Contrast: AddAdjustment("Contrast", "editor.contrast", -100, 100, 0, 1, () => _draft.Contrast, v => _draft = _draft with { Contrast = v }); break;
                case EditorTool.Gamma: AddAdjustment("Gamma", "editor.gamma", 0.1, 4, 1, 0.1, () => _draft.Gamma, v => _draft = _draft with { Gamma = v }); break;
                case EditorTool.Hue: AddAdjustment("Hue", "editor.hue", -180, 180, 0, 1, () => _draft.Hue, v => _draft = _draft with { Hue = v }); break;
                case EditorTool.Saturation: AddAdjustment("Saturation", "editor.saturation", -100, 100, 0, 1, () => _draft.Saturation, v => _draft = _draft with { Saturation = v }); break;
                case EditorTool.Lightness: AddAdjustment("Lightness", "editor.lightness", -100, 100, 0, 1, () => _draft.Lightness, v => _draft = _draft with { Lightness = v }); break;
                case EditorTool.WhiteBalance:
                    AddAdjustment("Temperature", "editor.temperature", -100, 100, 0, 1, () => _draft.Temperature, v => _draft = _draft with { Temperature = v });
                    AddAdjustment("Tint", "editor.tint", -100, 100, 0, 1, () => _draft.Tint, v => _draft = _draft with { Tint = v }); break;
            }
            if (!RegionActive)
            {
                var note = new TextBlock { FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                Loc.SetKey(note, "editor.adjustNote"); EditorToolPanel.Children.Add(note);
            }
            EditorToolPanel.Children.Add(EditorButton("EditorApplyButton", "editor.apply", () => _ = CommitEditorDraftAsync()));
            EditorToolPanel.Children.Add(EditorButton("EditorResetButton", "editor.reset", () => _ = CancelEditorDraftAsync()));
            EditorToolPanel.Children.Add(EditorButton("EditorCancelToolButton", "common.cancel", () => _ = CancelToolAsync()));
        }
        finally { _buildingTool = false; LayoutEditorImage(); UpdateEditorState(); }
    }

    private void AddStepButton(string name, string key, ImageEdit edit)
        => EditorToolPanel.Children.Add(EditorButton(name, key, () => _ = ApplyEditorStepAsync(edit)));

    private void BuildEditorSharpenTool()
    {
        var settings = _effectDraft?.Sharpening ?? new();
        void Change(SharpenSettings value) { settings = value; _effectDraft = value.Amount == 0 ? null : ImageEdit.Sharpen(value); }
        AddAdjustment("Amount", "editor.amount", 0, 300, 0, 1, () => settings.Amount, v => Change(settings with { Amount = v }));
        AddAdjustment("Radius", "editor.radius", .1, 10, 1, .1, () => settings.Radius, v => Change(settings with { Radius = v }));
        AddAdjustment("Threshold", "editor.threshold", 0, 100, 0, .1, () => settings.Threshold, v => Change(settings with { Threshold = v }));
    }

    private void BuildEditorBlackWhiteTool()
    {
        var settings = _effectDraft?.Monochrome ?? new();
        void Change(BlackWhiteSettings value) { settings = value; _effectDraft = ImageEdit.BlackWhite(value); }
        AddAdjustment("Red", "editor.redWeight", 0, 100, 21.26, .1, () => settings.Red, v => Change(settings with { Red = v }));
        AddAdjustment("Green", "editor.greenWeight", 0, 100, 71.52, .1, () => settings.Green, v => Change(settings with { Green = v }));
        AddAdjustment("Blue", "editor.blueWeight", 0, 100, 7.22, .1, () => settings.Blue, v => Change(settings with { Blue = v }));
    }

    private async Task CancelToolAsync()
    {
        await CancelEditorDraftAsync(); CancelEditorCrop(); _tool = EditorTool.None; RefreshEditorTool(); EditorToolScroll.Offset = default;
    }

    private void AddAdjustment(string name, string key, double minimum, double maximum, double neutral, double increment, Func<double> get, Action<double> set)
    {
        var label = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap }; Loc.SetKey(label, key);
        var value = new NumericUpDown { Name = "EditorValue" + name, Minimum = (decimal)minimum, Maximum = (decimal)maximum,
            Value = (decimal)get(), Increment = (decimal)increment, FormatString = "0.##", HorizontalAlignment = HorizontalAlignment.Stretch };
        var slider = new Slider { Name = "EditorSlider" + name, Minimum = minimum, Maximum = maximum, Value = get(),
            TickFrequency = increment, IsSnapToTickEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        Loc.SetName(value, key); Loc.SetName(slider, key);
        var syncing = false;
        void Change(double number)
        {
            if (syncing || _buildingTool) return;
            syncing = true;
            try { number = Math.Clamp(number, minimum, maximum); set(number); number = get(); value.Value = (decimal)number; slider.Value = number; }
            finally { syncing = false; }
            UpdateEditorState();
            if (!RegionActive || HasDraft) _ = PreviewEditorDraftAsync();
        }
        value.ValueChanged += (_, _) => { if (value.Value is { } number) Change((double)number); };
        slider.ValueChanged += (_, _) => Change(slider.Value);
        slider.DoubleTapped += (_, e) => { Change(neutral); e.Handled = true; };
        EditorToolPanel.Children.Add(label); EditorToolPanel.Children.Add(value); EditorToolPanel.Children.Add(slider);
    }

    private void BuildEditorResizeTool()
    {
        var original = _basis!.ImageSize;
        var width = new NumericUpDown { Name = "EditorResizeWidth", Minimum = 1, Maximum = ImageDecodeLimits.Default.MaxDimension, Value = original.Width, Increment = 1, FormatString = "0" };
        var height = new NumericUpDown { Name = "EditorResizeHeight", Minimum = 1, Maximum = ImageDecodeLimits.Default.MaxDimension, Value = original.Height, Increment = 1, FormatString = "0" };
        var units = new ComboBox { Name = "EditorResizeUnits", ItemsSource = new[] { "px", "%" }, SelectedIndex = 0 };
        var ratio = new CheckBox { Name = "EditorResizeKeepRatio", IsChecked = true }; Loc.SetKey(ratio, "resize.keepRatio");
        ResizeFilter[] filters = [ResizeFilter.Lanczos, ResizeFilter.Nearest, ResizeFilter.Bilinear, ResizeFilter.Bicubic];
        var sampling = new ComboBox { Name = "EditorResizeFilter", SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = filters,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ResizeFilter>((filter, _) =>
            {
                var text = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
                text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
                if (filter == ResizeFilter.Lanczos) text.Text = "Lanczos";
                else Loc.SetKey(text, filter switch
                {
                    ResizeFilter.Nearest => "editor.filterNearest",
                    ResizeFilter.Bilinear => "editor.filterBilinear",
                    ResizeFilter.Bicubic => "editor.filterBicubic",
                    _ => throw new ArgumentOutOfRangeException(nameof(filter)),
                });
                return text;
            }) };
        var output = new TextBlock { Name = "EditorResizeOutput", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var target = original;
        var syncing = false;
        var apply = EditorButton("EditorApplyResize", "editor.apply", () => _ = ApplyResizeAsync());
        void DisplayValues()
        {
            syncing = true;
            try
            {
                var percent = units.SelectedIndex == 1;
                foreach (var (input, edge, value) in new[] { (width, original.Width, target.Width), (height, original.Height, target.Height) })
                {
                    input.Minimum = percent ? 100m / edge : 1;
                    input.Maximum = percent ? ImageDecodeLimits.Default.MaxDimension * 100m / edge : ImageDecodeLimits.Default.MaxDimension;
                    input.Increment = percent ? 0.1m : 1;
                    input.FormatString = percent ? "0.####" : "0";
                    input.Value = percent ? value * 100m / edge : value;
                }
                output.Text = $"{target.Width:N0} × {target.Height:N0} px ({target.PixelCount / 1_000_000.0:0.##} MP)";
                apply.IsEnabled = target != original;
            }
            finally { syncing = false; }
        }
        void Follow(bool fromWidth)
        {
            if (syncing) return;
            if (width.Value is not { } w || height.Value is not { } h) { apply.IsEnabled = false; return; }
            var percent = units.SelectedIndex == 1;
            var percentWidth = w; var percentHeight = h;
            if (percent)
            {
                if (ratio.IsChecked == true)
                    percentWidth = percentHeight = Math.Clamp(fromWidth ? w : h,
                        Math.Max(width.Minimum, height.Minimum), Math.Min(width.Maximum, height.Maximum));
                w = percentWidth * original.Width / 100; h = percentHeight * original.Height / 100;
            }
            w = Math.Clamp(Math.Round(w, MidpointRounding.AwayFromZero), 1, ImageDecodeLimits.Default.MaxDimension);
            h = Math.Clamp(Math.Round(h, MidpointRounding.AwayFromZero), 1, ImageDecodeLimits.Default.MaxDimension);
            if (!percent && ratio.IsChecked == true)
            {
                if (fromWidth)
                {
                    w = Math.Min(w, Math.Floor(ImageDecodeLimits.Default.MaxDimension * (decimal)original.Width / original.Height));
                    h = Math.Max(1, Math.Round(w * original.Height / original.Width, MidpointRounding.AwayFromZero));
                }
                else
                {
                    h = Math.Min(h, Math.Floor(ImageDecodeLimits.Default.MaxDimension * (decimal)original.Height / original.Width));
                    w = Math.Max(1, Math.Round(h * original.Width / original.Height, MidpointRounding.AwayFromZero));
                }
            }
            target = new((int)w, (int)h);
            apply.IsEnabled = target != original;
            syncing = true;
            try
            {
                width.Value = percent ? percentWidth : w; height.Value = percent ? percentHeight : h;
                output.Text = $"{target.Width:N0} × {target.Height:N0} px ({target.PixelCount / 1_000_000.0:0.##} MP)";
            }
            finally { syncing = false; }
        }
        width.ValueChanged += (_, _) => Follow(true); height.ValueChanged += (_, _) => Follow(false);
        ratio.IsCheckedChanged += (_, _) => Follow(true);
        units.SelectionChanged += (_, _) => DisplayValues();
        AddEditorField("editor.resizeUnits", units);
        AddEditorField("resize.width", width); AddEditorField("resize.height", height); EditorToolPanel.Children.Add(ratio);
        AddEditorField("editor.resampling", sampling); AddEditorField("editor.outputSize", output);
        var note = new TextBlock { FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap }; Loc.SetKey(note, "editor.resizeNote"); EditorToolPanel.Children.Add(note);
        EditorToolPanel.Children.Add(apply);
        DisplayValues();
        async Task ApplyResizeAsync()
        {
            if (width.Value is null || height.Value is null || sampling.SelectedIndex < 0) return;
            if (target.PixelCount > ImageDecodeLimits.Default.MaxPixels)
            { EditorStatus.Text = L.F("resize.tooLarge", target, ImageDecodeLimits.Default.MaxPixels / 1_000_000); return; }
            if (target != _basis!.ImageSize) await ApplyEditorStepAsync(ImageEdit.Resize(target, filters[sampling.SelectedIndex]));
            RefreshEditorTool();
        }
    }

    private void AddEditorField(string key, Control input)
    {
        var label = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap }; Loc.SetKey(label, key); Loc.SetName(input, key);
        EditorToolPanel.Children.Add(label); EditorToolPanel.Children.Add(input);
    }

    private async Task OpenEditorUpscaleAsync()
    {
        if (!Ready || _session is null) return;
        var source = _session.SourcePath; var edits = _edits.Edits.ToArray();
        var saved = await AiUpscaleWindow.ShowAsync(this, SavedPath ?? _source, _basis!.ImageSize, AiUpscaler.Support, _gpu(),
            (model, scale, progress, token) => AiUpscaler.UpscaleAsync(source, _page, edits, model, scale, progress, token), _quality, _saveOptions,
            protectedOriginal: CanSaveOriginal ? null : _source);
        if (saved is null || _closed) return;
        SavedPath = saved; _closeConfirmed = true; Close();
    }
}
