using ImageMagick;

namespace Picvium.Imaging.Upscale;

/// <summary>
/// Transparency around the AI inference, ported from ImageUpscaler (Imaging/AlphaEdges.cs, D-075): the network only sees
/// RGB, transparent pixels get the nearest visible color first, and alpha is enlarged separately, never generated.
/// </summary>
internal static class AlphaEdges
{
    /// <summary>How far (4-neighbour steps) visible colors spread into fully transparent pixels.</summary>
    internal const int Reach = 32;

    /// <summary>
    /// Packed RGB for the engine. Fully transparent pixels within <see cref="Reach"/> steps of a visible pixel take its
    /// color, so a transparent black border is not treated as black content; farther ones keep their stored color.
    /// The same breadth-first order as ImageUpscaler, so both produce the same engine input.
    /// </summary>
    internal static byte[] ColorInput(byte[] rgba, int width, int height, bool hasAlpha, CancellationToken token)
    {
        var count = checked(width * height);
        var source = rgba;
        if (hasAlpha)
        {
            source = (byte[])rgba.Clone();
            var distance = new byte[count];
            Array.Fill(distance, byte.MaxValue);
            var queue = new Queue<int>();
            for (var i = 0; i < count; i++)
            {
                if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                if (source[i * 4 + 3] == 0) continue;
                distance[i] = 0;
                var x = i % width;
                if ((x > 0 && source[(i - 1) * 4 + 3] == 0) ||
                    (x + 1 < width && source[(i + 1) * 4 + 3] == 0) ||
                    (i >= width && source[(i - width) * 4 + 3] == 0) ||
                    (i + width < count && source[(i + width) * 4 + 3] == 0)) queue.Enqueue(i);
            }
            var processed = 0;
            while (queue.Count > 0)
            {
                var i = queue.Dequeue();
                if ((processed++ & 65535) == 0) token.ThrowIfCancellationRequested();
                if (distance[i] >= Reach) continue;
                var x = i % width;
                if (x > 0) Fill(i - 1, i);
                if (x + 1 < width) Fill(i + 1, i);
                if (i >= width) Fill(i - width, i);
                if (i + width < count) Fill(i + width, i);
            }

            void Fill(int target, int from)
            {
                if (distance[target] != byte.MaxValue) return;
                distance[target] = (byte)(distance[from] + 1);
                Array.Copy(source, from * 4, source, target * 4, 3);
                queue.Enqueue(target);
            }
        }
        var rgb = new byte[count * 3];
        for (var i = 0; i < count; i++)
        {
            rgb[i * 3] = source[i * 4];
            rgb[i * 3 + 1] = source[i * 4 + 1];
            rgb[i * 3 + 2] = source[i * 4 + 2];
        }
        return rgb;
    }

    /// <summary>The alpha bytes of packed RGBA, or null when the image has no alpha.</summary>
    internal static byte[]? Extract(byte[] rgba, bool hasAlpha)
    {
        if (!hasAlpha) return null;
        var alpha = new byte[rgba.Length / 4];
        for (var i = 0; i < alpha.Length; i++) alpha[i] = rgba[i * 4 + 3];
        return alpha;
    }

    /// <summary>
    /// Sets <paramref name="image"/>'s alpha to <paramref name="alpha"/> (source size) enlarged with the triangle filter:
    /// non-ringing, bounded coverage.
    /// </summary>
    internal static void Apply(MagickImage image, byte[]? alpha, int width, int height)
    {
        if (alpha is null) return;
        var gray = new byte[alpha.Length * 3];
        for (var i = 0; i < alpha.Length; i++) gray[i * 3] = gray[i * 3 + 1] = gray[i * 3 + 2] = alpha[i];
        using var coverage = new MagickImage();
        coverage.ReadPixels(gray, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGB));
        coverage.FilterType = FilterType.Triangle;
        coverage.Resize(new MagickGeometry(image.Width, image.Height) { IgnoreAspectRatio = true });
        image.Alpha(AlphaAction.Set);
        image.Composite(coverage, CompositeOperator.CopyAlpha);
    }
}
