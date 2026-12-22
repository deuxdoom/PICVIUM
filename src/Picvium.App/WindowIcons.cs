using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Path = Avalonia.Controls.Shapes.Path;

namespace Picvium.App;

/// <summary>Small native titlebar icons drawn from the same built-in UI geometry, cached for the app lifetime.</summary>
internal static class WindowIcons
{
    private static readonly Dictionary<string, WindowIcon> Cache = new(StringComparer.Ordinal);

    internal static WindowIcon Settings => Get("SettingsOutlineGeometry", "SettingsFillGeometry", "SettingsIconFill");
    internal static WindowIcon Toolbar => Get("CustomizeToolbarGeometry", "CustomizeToolbarFillGeometry", "CustomizeIconFill");
    internal static WindowIcon Search => Get("SearchOutlineGeometry", "ZoomLensFillGeometry", "ZoomInIconFill");
    internal static WindowIcon Resize => Get("ResizeOutlineGeometry", "ResizeFillGeometry", "ResizeIconFill");
    internal static WindowIcon AiUpscale => Get("AiUpscaleOutlineGeometry", "AiUpscaleFillGeometry", "AiUpscaleIconFill");

    private static WindowIcon Get(string outline, string fill, string color)
    {
        Avalonia.Threading.Dispatcher.UIThread.VerifyAccess();
        if (Cache.TryGetValue(outline, out var cached)) return cached;
        var app = Application.Current!;
        var drawing = new Panel { Width = 20, Height = 20 };
        drawing.Children.Add(new Path { Data = (Geometry)app.FindResource(fill)!, Fill = (IBrush)app.FindResource(color)! });
        drawing.Children.Add(new Path
        {
            Data = (Geometry)app.FindResource(outline)!, Stroke = (IBrush)app.FindResource("TextPrimary")!,
            StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        });
        // This is UI geometry rendering, with no file decode, external resource or background processing.
        var view = new Viewbox { Width = 32, Height = 32, Child = drawing };
        view.Measure(new Size(32, 32));
        view.Arrange(new Rect(0, 0, 32, 32));
        using var bitmap = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
        bitmap.Render(view);
        var icon = new WindowIcon(bitmap);
        Cache.Add(outline, icon);
        return icon;
    }
}
