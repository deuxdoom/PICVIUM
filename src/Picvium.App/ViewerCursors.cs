using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Picvium.App;

// Original vector shapes, rasterized once per window/DPI. Keep bitmap and native cursor lifetimes together.
internal sealed class ViewerCursors : IDisposable
{
    internal enum Shape { ZoomIn, OpenHand, ClosedHand }
    private readonly List<Bitmap> _images = [];
    private readonly List<Cursor> _cursors = [];
    internal double Scaling { get; }
    internal Cursor ZoomIn { get; }
    internal Cursor OpenHand { get; }
    internal Cursor ClosedHand { get; }

    internal ViewerCursors(double scaling)
    {
        Scaling = Math.Clamp(scaling, 1, 4);
        try
        {
            ZoomIn = Create(Shape.ZoomIn, 12, 12);
            OpenHand = Create(Shape.OpenHand, 16, 17);
            ClosedHand = Create(Shape.ClosedHand, 16, 17);
        }
        catch { Dispose(); throw; }
    }

    private Cursor Create(Shape shape, int x, int y)
    {
        var image = Render(shape, Scaling); _images.Add(image);
        var cursor = new Cursor(image, new PixelPoint((int)Math.Round(x * Scaling), (int)Math.Round(y * Scaling)));
        _cursors.Add(cursor); return cursor;
    }

    internal static RenderTargetBitmap Render(Shape shape, double scaling)
    {
        var size = (int)Math.Ceiling(32 * scaling);
        var image = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96 * scaling, 96 * scaling));
        try
        {
            using var drawing = image.CreateDrawingContext();
            var outline = new Pen(Brushes.Black, 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            if (shape == Shape.ZoomIn)
            {
                drawing.DrawLine(new Pen(Brushes.White, 6, lineCap: PenLineCap.Round), new(18, 18), new(27, 27));
                drawing.DrawLine(new Pen(Brushes.Black, 3.5, lineCap: PenLineCap.Round), new(18, 18), new(27, 27));
                drawing.DrawEllipse(Brushes.White, outline, new Point(12, 12), 8.5, 8.5);
                drawing.DrawLine(outline, new(8, 12), new(16, 12));
                drawing.DrawLine(outline, new(12, 8), new(12, 16));
            }
            else
            {
                var path = shape == Shape.OpenHand
                    ? "M9 17 L7 14 C5 12 2 15 4 17 L9 24 C10 27 12 29 16 29 H22 C26 29 28 26 28 22 V12 C28 9 24 9 24 12 V15 H23 V7 C23 4 19 4 19 7 V14 H18 V5 C18 2 14 2 14 5 V14 H13 V7 C13 4 9 4 9 7 Z"
                    : "M8 16 V12 C8 9 12 9 12 12 V14 H13 V10 C13 7 17 7 17 10 V14 H18 V11 C18 8 22 8 22 11 V15 H23 V13 C23 10 27 10 27 13 V22 C27 27 23 29 18 29 H15 C11 29 9 27 7 24 L4 20 C2 17 5 14 8 16 Z";
                drawing.DrawGeometry(Brushes.White, outline, StreamGeometry.Parse(path));
                if (shape == Shape.ClosedHand)
                    drawing.DrawGeometry(null, outline, StreamGeometry.Parse("M8 16 L13 20 M13 14 V17 M18 14 V17 M23 15 V18"));
            }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var cursor in _cursors) cursor.Dispose();
        foreach (var image in _images) image.Dispose();
        _cursors.Clear(); _images.Clear();
    }
}
