using Avalonia;
using Picvium.Core.Imaging;
using PixelRect = Picvium.Core.Imaging.PixelRect;

namespace Picvium.App;

internal static class RegionDrag
{
    // Use display DIPs for the click threshold and source pixels for coverage, in either drag direction.
    internal static bool Moved(Point start, Point end)
        => Math.Abs(end.X - start.X) >= 3 || Math.Abs(end.Y - start.Y) >= 3;

    internal static PixelRect Area(Point start, Point end, ImagePixelSize size)
    {
        var left = Math.Clamp((int)Math.Floor(Math.Min(start.X, end.X)), 0, size.Width - 1);
        var top = Math.Clamp((int)Math.Floor(Math.Min(start.Y, end.Y)), 0, size.Height - 1);
        var right = Math.Clamp((int)Math.Ceiling(Math.Max(start.X, end.X)), left + 1, size.Width);
        var bottom = Math.Clamp((int)Math.Ceiling(Math.Max(start.Y, end.Y)), top + 1, size.Height);
        return new(left, top, right - left, bottom - top);
    }
}
