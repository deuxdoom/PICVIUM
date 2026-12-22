namespace Picvium.Core.Imaging;

/// <summary>What happens to a frame's area after it was shown, before the next frame is drawn.</summary>
public enum FrameDisposal
{
    /// <summary>Leave the frame in place (GIF 0/1, APNG NONE, WebP no dispose).</summary>
    None,
    /// <summary>Clear the frame area to transparent (GIF 2, APNG BACKGROUND, WebP dispose).</summary>
    Background,
    /// <summary>Restore the frame area to what it was before the frame (GIF 3, APNG PREVIOUS).</summary>
    Previous,
}

/// <summary>How a frame's pixels combine with the canvas.</summary>
public enum FrameBlend
{
    /// <summary>Replace the area, alpha included.</summary>
    Source,
    /// <summary>Alpha-composite over the canvas (straight alpha).</summary>
    Over,
}

/// <summary>A rectangle in image pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// Composes animation frames into full pictures, 8-bit BGRA with straight alpha. Disposal follows browsers and the
/// APNG/WebP specifications: "background" clears to transparent (not to a GIF background colour), and "previous"
/// on the first frame therefore behaves like "background". Parts of a frame outside the canvas are clipped.
/// </summary>
public sealed class AnimationCanvas
{
    private readonly byte[] _pixels;
    private byte[] _saved = [];
    private PixelRect _pendingArea;
    private FrameDisposal _pending = FrameDisposal.None;

    public AnimationCanvas(ImagePixelSize size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size.Width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size.Height, 1);
        Size = size;
        _pixels = new byte[checked(size.Width * size.Height * 4)];
    }

    public ImagePixelSize Size { get; }

    /// <summary>The composed picture after the last <see cref="Draw"/>, rows of <c>Width * 4</c> bytes.</summary>
    public ReadOnlySpan<byte> Pixels => _pixels;

    /// <summary>
    /// Applies the previous frame's disposal, then draws <paramref name="frame"/> (rows of
    /// <c>area.Width * 4</c> bytes) at <paramref name="area"/>. <paramref name="disposal"/> is applied before the next
    /// call, so <see cref="Pixels"/> shows this frame until then.
    /// </summary>
    public void Draw(ReadOnlySpan<byte> frame, PixelRect area, FrameBlend blend, FrameDisposal disposal)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frame.Length, (long)area.Width * area.Height * 4);
        ApplyPendingDisposal();
        var clip = Clip(area);
        if (disposal == FrameDisposal.Previous)
            Save(clip);
        var canvasRow = Size.Width * 4;
        var frameRow = area.Width * 4;
        for (var y = 0; y < clip.Height; y++)
        {
            var source = frame.Slice((clip.Y - area.Y + y) * frameRow + (clip.X - area.X) * 4, clip.Width * 4);
            var target = _pixels.AsSpan((clip.Y + y) * canvasRow + clip.X * 4, clip.Width * 4);
            if (blend == FrameBlend.Source)
                source.CopyTo(target);
            else
                BlendOver(source, target);
        }
        _pending = disposal;
        _pendingArea = clip;
    }

    // Straight-alpha "over": a = sa + da(1 - sa), c = (sc sa + dc da (1 - sa)) / a, in integers scaled by 255.
    private static void BlendOver(ReadOnlySpan<byte> source, Span<byte> target)
    {
        for (var i = 0; i < source.Length; i += 4)
        {
            int sa = source[i + 3];
            if (sa == 255)
            {
                source.Slice(i, 4).CopyTo(target.Slice(i, 4));
                continue;
            }
            if (sa == 0)
                continue;
            int da = target[i + 3];
            var weight = da * (255 - sa);
            var alpha = sa * 255 + weight;
            for (var c = 0; c < 3; c++)
                target[i + c] = (byte)((source[i + c] * sa * 255 + target[i + c] * weight + alpha / 2) / alpha);
            target[i + 3] = (byte)((alpha + 127) / 255);
        }
    }

    private void ApplyPendingDisposal()
    {
        var area = _pendingArea;
        var canvasRow = Size.Width * 4;
        var areaRow = area.Width * 4;
        for (var y = 0; y < area.Height; y++)
        {
            var target = _pixels.AsSpan((area.Y + y) * canvasRow + area.X * 4, areaRow);
            if (_pending == FrameDisposal.Background)
                target.Clear();
            else if (_pending == FrameDisposal.Previous)
                _saved.AsSpan(y * areaRow, areaRow).CopyTo(target);
        }
        _pending = FrameDisposal.None;
    }

    private void Save(PixelRect area)
    {
        var areaRow = area.Width * 4;
        if (_saved.Length < areaRow * area.Height)
            _saved = new byte[areaRow * area.Height];
        for (var y = 0; y < area.Height; y++)
            _pixels.AsSpan((area.Y + y) * Size.Width * 4 + area.X * 4, areaRow).CopyTo(_saved.AsSpan(y * areaRow));
    }

    private PixelRect Clip(PixelRect area)
    {
        var left = Math.Clamp(area.X, 0, Size.Width);
        var top = Math.Clamp(area.Y, 0, Size.Height);
        var right = (int)Math.Clamp((long)area.X + area.Width, left, Size.Width);
        var bottom = (int)Math.Clamp((long)area.Y + area.Height, top, Size.Height);
        return new PixelRect(left, top, right - left, bottom - top);
    }
}
