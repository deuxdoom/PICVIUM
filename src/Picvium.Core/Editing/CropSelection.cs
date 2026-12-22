using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

/// <summary>Crop selection math in image pixels (T3-02): drawing, moving and corner resizing, kept inside the image.</summary>
public static class CropSelection
{
    /// <summary>
    /// Aspect ratios offered for cropping (width:height). 0 means free; <c>double.NaN</c> means the image's own ratio.
    /// <c>free</c> and <c>original</c> are stable IDs the UI translates; the numeric labels are shown as written.
    /// </summary>
    public static IReadOnlyList<(string Label, double Ratio)> Ratios { get; } =
    [
        ("free", 0), ("original", double.NaN), ("1:1", 1), ("4:3", 4 / 3.0), ("3:2", 1.5), ("16:9", 16 / 9.0),
        ("3:4", 3 / 4.0), ("2:3", 2 / 3.0), ("9:16", 9 / 16.0),
    ];

    public static double Resolve(double ratio, ImagePixelSize image) => double.IsNaN(ratio) ? (double)image.Width / image.Height : ratio;

    /// <summary>
    /// The rectangle dragged from <paramref name="anchorX"/>,<paramref name="anchorY"/> to the pointer, clipped to the image and,
    /// with a ratio, the largest rectangle of that ratio that fits the drag inside the image.
    /// </summary>
    public static PixelRect FromDrag(double anchorX, double anchorY, double pointerX, double pointerY, double ratio,
        ImagePixelSize image)
    {
        anchorX = Math.Clamp(anchorX, 0, image.Width);
        anchorY = Math.Clamp(anchorY, 0, image.Height);
        pointerX = Math.Clamp(pointerX, 0, image.Width);
        pointerY = Math.Clamp(pointerY, 0, image.Height);
        var dx = pointerX - anchorX;
        var dy = pointerY - anchorY;
        if (ratio > 0)
        {
            // Keep the larger extent and derive the other one, then shrink both if that leaves the image.
            var width = Math.Max(Math.Abs(dx), Math.Abs(dy) * ratio);
            var height = width / ratio;
            var roomX = dx < 0 ? anchorX : image.Width - anchorX;
            var roomY = dy < 0 ? anchorY : image.Height - anchorY;
            var scale = Math.Min(1, Math.Min(roomX / Math.Max(width, 1e-9), roomY / Math.Max(height, 1e-9)));
            width *= scale;
            height *= scale;
            dx = dx < 0 ? -width : width;
            dy = dy < 0 ? -height : height;
        }
        return Normalize(anchorX, anchorY, anchorX + dx, anchorY + dy);
    }

    /// <summary>Moves the selection by whole pixels, keeping it inside the image.</summary>
    public static PixelRect Move(PixelRect area, double dx, double dy, ImagePixelSize image)
        => area with
        {
            X = (int)Math.Clamp(Math.Round(area.X + dx), 0, image.Width - area.Width),
            Y = (int)Math.Clamp(Math.Round(area.Y + dy), 0, image.Height - area.Height),
        };

    /// <summary>Drags one corner (0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left); the opposite corner stays.</summary>
    public static PixelRect ResizeCorner(PixelRect area, int corner, double pointerX, double pointerY, double ratio,
        ImagePixelSize image)
    {
        var anchorX = corner is 0 or 3 ? area.X + area.Width : area.X;
        var anchorY = corner is 0 or 1 ? area.Y + area.Height : area.Y;
        return FromDrag(anchorX, anchorY, pointerX, pointerY, ratio, image);
    }

    private static PixelRect Normalize(double x1, double y1, double x2, double y2)
    {
        // Halves round up (22.5 -> 23), not to even.
        var left = (int)Math.Round(Math.Min(x1, x2), MidpointRounding.AwayFromZero);
        var top = (int)Math.Round(Math.Min(y1, y2), MidpointRounding.AwayFromZero);
        var right = (int)Math.Round(Math.Max(x1, x2), MidpointRounding.AwayFromZero);
        var bottom = (int)Math.Round(Math.Max(y1, y2), MidpointRounding.AwayFromZero);
        return new PixelRect(left, top, right - left, bottom - top);
    }
}
