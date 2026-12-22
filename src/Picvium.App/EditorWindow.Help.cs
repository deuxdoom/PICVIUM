using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Picvium.App.Localization;

namespace Picvium.App;

internal partial class EditorWindow
{
    private Button? _toolInfo;

    private void ShowEditorGuide(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        CloseEditorHelp();
        FeatureGuideWindow.Open(this, _tool == EditorTool.None ? "edit.mode" : ToolKey(_tool));
    }

    private bool CloseEditorHelp()
    {
        if (_toolInfo is not { } info || !ToolTip.GetIsOpen(info)) return false;
        ToolTip.SetIsOpen(info, false);
        return true;
    }

    private Button EditorToolInfo(EditorTool tool)
    {
        CloseEditorHelp();
        var info = new Button { Name = "EditorToolInfo", Width = 28, Height = 28, MinWidth = 28, MinHeight = 28,
            Padding = new Thickness(4), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        var icon = new Avalonia.Controls.Shapes.Path { Width = 18, Height = 18, Stretch = Stretch.Uniform,
            Data = Geometry.Parse("M10,1.5 A8.5,8.5 0 1 1 9.999,1.5 M10,5.5 V6 M10,9 V14.5"),
            StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round };
        icon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, info.GetObservable(Button.ForegroundProperty));
        info.Content = icon; Loc.SetName(info, "editor.toolInfo");
        var text = new TextBlock { MaxWidth = 280, TextWrapping = TextWrapping.Wrap };
        Loc.SetKey(text, "editor.help." + ToolKey(tool)[7..]);
        // A tooltip lives in a popup: bind to the editor's Graphite resources explicitly.
        text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var tip = new ToolTip { Content = text, Padding = new Thickness(12, 8) };
        tip.Bind(TemplatedControl.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        tip.Bind(TemplatedControl.BackgroundProperty, this.GetResourceObservable("SurfaceElevated"));
        tip.Bind(TemplatedControl.BorderBrushProperty, this.GetResourceObservable("Border"));
        ToolTip.SetTip(info, tip); ToolTip.SetShowDelay(info, 250); ToolTip.SetPlacement(info, PlacementMode.Bottom);
        info.Click += (_, _) => ToolTip.SetIsOpen(info, true);
        info.GotFocus += (_, _) => ToolTip.SetIsOpen(info, true);
        info.LostFocus += (_, _) => ToolTip.SetIsOpen(info, false);
        info.DetachedFromVisualTree += (_, _) => ToolTip.SetIsOpen(info, false);
        _toolInfo = info;
        return info;
    }
}
