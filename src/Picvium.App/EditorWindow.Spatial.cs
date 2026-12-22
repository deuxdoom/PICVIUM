using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Imaging;

namespace Picvium.App;

internal partial class EditorWindow
{
    private void BuildEditorVignetteTool()
    {
        var settings = _effectDraft?.VignetteMask ?? new();
        void Change(VignetteSettings value) { settings = value; _effectDraft = value.Amount == 0 ? null : ImageEdit.Vignette(value); }
        AddAdjustment("VignetteAmount", "editor.vignetteAmount", -100, 100, 0, 1, () => settings.Amount, v => Change(settings with { Amount = v }));
        AddAdjustment("CenterX", "editor.centerX", 0, 100, 50, 1, () => settings.CenterX * 100, v => Change(settings with { CenterX = v / 100 }));
        AddAdjustment("CenterY", "editor.centerY", 0, 100, 50, 1, () => settings.CenterY * 100, v => Change(settings with { CenterY = v / 100 }));
        AddAdjustment("VignetteRadius", "editor.vignetteRadius", .1, 2, 1, .1, () => settings.Radius, v => Change(settings with { Radius = v }));
        AddAdjustment("Feather", "editor.feather", 0, 100, 50, 1, () => settings.Feather, v => Change(settings with { Feather = v }));
    }

    private void BuildEditorStraightenTool()
    {
        var settings = _effectDraft?.Straightening ?? new();
        var output = new TextBlock { Name = "EditorStraightenOutput", TextWrapping = TextWrapping.Wrap };
        void ShowOutput()
        {
            var size = settings.OutputSize(_basis!.ImageSize);
            output.Text = $"{size.Width:N0} × {size.Height:N0} px ({size.PixelCount / 1_000_000.0:0.##} MP)";
        }
        bool Change(StraightenSettings value)
        {
            var size = value.OutputSize(_basis!.ImageSize);
            if (size.Width > ImageDecodeLimits.Default.MaxDimension || size.Height > ImageDecodeLimits.Default.MaxDimension || size.PixelCount > ImageDecodeLimits.Default.MaxPixels)
            { EditorStatus.Text = L.F("resize.tooLarge", size, ImageDecodeLimits.Default.MaxPixels / 1_000_000); return false; }
            settings = value; _effectDraft = value.Angle == 0 ? null : ImageEdit.Straighten(value); ShowOutput(); return true;
        }
        AddAdjustment("Angle", "editor.angle", -45, 45, 0, .1, () => settings.Angle, v => Change(settings with { Angle = v }));
        var crop = new CheckBox { Name = "EditorStraightenAutoCrop", IsChecked = settings.AutoCrop }; Loc.SetKey(crop, "editor.autoCrop");
        var syncing = false;
        crop.IsCheckedChanged += (_, _) =>
        {
            if (syncing || _buildingTool) return;
            if (!Change(settings with { AutoCrop = crop.IsChecked == true }))
            { syncing = true; crop.IsChecked = settings.AutoCrop; syncing = false; return; }
            UpdateEditorState(); _ = PreviewEditorDraftAsync();
        };
        EditorToolPanel.Children.Add(crop); AddEditorField("editor.outputSize", output); ShowOutput();
    }

    private void UpdateEditorStraightenGrid()
    {
        EditorStraightenOverlay.IsVisible = _tool == EditorTool.Straighten && !_comparing && _basis is not null;
        EditorStraightenOverlay.Children.Clear();
        if (!EditorStraightenOverlay.IsVisible) return;
        var left = (EditorViewport.Bounds.Width - EditorImage.Width) / 2 + _editorPan.X;
        var top = (EditorViewport.Bounds.Height - EditorImage.Height) / 2 + _editorPan.Y;
        void Line(Point start, Point end)
        {
            var line = new Line { StartPoint = start, EndPoint = end, StrokeThickness = 1, Opacity = .45 };
            line.Bind(Shape.StrokeProperty, this.GetResourceObservable("TextPrimary")); EditorStraightenOverlay.Children.Add(line);
        }
        for (var i = 1; i < 5; i++)
        {
            var fraction = i / 5.0;
            Line(new(left + EditorImage.Width * fraction, top), new(left + EditorImage.Width * fraction, top + EditorImage.Height));
            Line(new(left, top + EditorImage.Height * fraction), new(left + EditorImage.Width, top + EditorImage.Height * fraction));
        }
    }
}
