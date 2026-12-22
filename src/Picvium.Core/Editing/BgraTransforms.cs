using System.Runtime.InteropServices;
using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

/// <summary>
/// Geometric edit steps on packed 8-bit BGRA pixels (rows of <c>Width * 4</c> bytes) for the on-screen preview.
/// Resampling (<see cref="EditKind.Resize"/>) belongs to the imaging engine; saving re-applies every step to the
/// full-precision source instead of these display pixels (D-041).
/// </summary>
public static class BgraTransforms
{
    public static byte[] Apply(byte[] source, ImagePixelSize size, ImageEdit edit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(source.Length, size.PixelCount * 4);
        if (edit.Kind == EditKind.Crop)
        {
            var area = edit.Area;
            // Validate before allocating the cropped preview, and widen sums so extreme coordinates cannot wrap.
            if (area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0
                || (long)area.X + area.Width > size.Width || (long)area.Y + area.Height > size.Height)
                throw new ArgumentOutOfRangeException(nameof(edit), $"Crop area {area} is outside {size}.");
        }
        var result = new byte[edit.SizeAfter(size).PixelCount * 4];
        var from = MemoryMarshal.Cast<byte, uint>(source.AsSpan(0, (int)(size.PixelCount * 4)));
        var to = MemoryMarshal.Cast<byte, uint>(result.AsSpan());
        int w = size.Width, h = size.Height;
        switch (edit.Kind)
        {
            case EditKind.RotateRight: // (x, y) -> (h - 1 - y, x) in an h-wide image
                for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    to[x * h + (h - 1 - y)] = from[y * w + x];
                break;
            case EditKind.RotateLeft: // (x, y) -> (y, w - 1 - x)
                for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    to[(w - 1 - x) * h + y] = from[y * w + x];
                break;
            case EditKind.Rotate180:
                for (var i = 0; i < from.Length; i++)
                    to[from.Length - 1 - i] = from[i];
                break;
            case EditKind.FlipHorizontal:
                for (var y = 0; y < h; y++)
                {
                    from.Slice(y * w, w).CopyTo(to.Slice(y * w, w));
                    to.Slice(y * w, w).Reverse();
                }
                break;
            case EditKind.FlipVertical:
                for (var y = 0; y < h; y++)
                    from.Slice(y * w, w).CopyTo(to.Slice((h - 1 - y) * w, w));
                break;
            case EditKind.Crop:
                var area = edit.Area;
                for (var y = 0; y < area.Height; y++)
                    from.Slice((area.Y + y) * w + area.X, area.Width).CopyTo(to.Slice(y * area.Width, area.Width));
                break;
            default:
                throw new ArgumentException($"{edit.Kind} is not a geometric step.", nameof(edit));
        }
        return result;
    }
}
