using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Upscale;

/// <summary>An AI upscale result: a new 8-bit sRGB image held by the engine until it is shown or saved.</summary>
public sealed class UpscaledImage : IDisposable
{
    private MagickImage? _image;
    private readonly byte[] _sourceRgba;

    /// <param name="sourceRgba">The prepared 8-bit RGBA source (<see cref="UpscalePlan.Source"/>), kept for <see cref="CompareCrop"/>.</param>
    internal UpscaledImage(MagickImage image, UpscalePlan plan, UpscaleModel model, IReadOnlyList<string> devices, TimeSpan elapsed,
        byte[] sourceRgba)
    {
        _image = image;
        _sourceRgba = sourceRgba;
        Size = new ImagePixelSize((int)image.Width, (int)image.Height);
        HasAlpha = image.HasAlpha;
        Plan = plan;
        Model = model;
        Devices = devices;
        Elapsed = elapsed;
    }

    public ImagePixelSize Size { get; }

    public bool HasAlpha { get; }

    public UpscalePlan Plan { get; }

    public UpscaleModel Model { get; }

    /// <summary>The GPU names the engine reported (ncnn lists every Vulkan GPU; it picks one itself).</summary>
    public IReadOnlyList<string> Devices { get; }

    public TimeSpan Elapsed { get; }

    /// <summary>Writes 8-bit BGRA rows with straight alpha, like <see cref="DecodedImage.CopyBgraTo"/>.</summary>
    public void CopyBgraTo(nint destination, int rowBytes, CancellationToken cancellationToken)
    {
        var image = _image ?? throw new ObjectDisposedException(nameof(UpscaledImage));
        ArgumentOutOfRangeException.ThrowIfZero(destination);
        PixelExport.CopyBgra(image, destination, rowBytes, cancellationToken);
    }

    /// <summary>
    /// The most detailed region of the result at 100% (at most <paramref name="side"/> pixels square) and the same region of
    /// the source enlarged by nearest neighbour: what the AI changed, at full size. Both are packed 8-bit BGRA, straight alpha.
    /// </summary>
    public unsafe (byte[] Source, byte[] Result, ImagePixelSize Size) CompareCrop(int side, CancellationToken cancellationToken)
    {
        var image = Image;
        var scale = Plan.Scale;
        // Whole source pixels, so both crops show exactly the same area.
        var width = Math.Clamp(side / scale, 1, Plan.Source.Width);
        var height = Math.Clamp(side / scale, 1, Plan.Source.Height);
        var (x, y) = DetailedRegion(width, height, cancellationToken);
        var size = new ImagePixelSize(width * scale, height * scale);
        using var source = new MagickImage();
        source.ReadPixels(_sourceRgba, new PixelReadSettings((uint)Plan.Source.Width, (uint)Plan.Source.Height, StorageType.Char, PixelMapping.RGBA));
        source.Crop(new MagickGeometry(x, y, (uint)width, (uint)height));
        source.ResetPage();
        source.FilterType = FilterType.Point;
        source.Resize(new MagickGeometry((uint)size.Width, (uint)size.Height) { IgnoreAspectRatio = true });
        using var result = (MagickImage)image.CloneArea(x * scale, y * scale, (uint)size.Width, (uint)size.Height);
        var before = new byte[size.PixelCount * 4];
        var after = new byte[size.PixelCount * 4];
        fixed (byte* a = before)
            PixelExport.CopyBgra(source, (nint)a, size.Width * 4, cancellationToken);
        fixed (byte* b = after)
            PixelExport.CopyBgra(result, (nint)b, size.Width * 4, cancellationToken);
        return (before, after, size);
    }

    /// <summary>
    /// The top-left source pixel of the <paramref name="width"/> × <paramref name="height"/> window with the most visible detail
    /// (summed luminance differences to the right and lower neighbours, weighted by alpha), on a quarter-window grid, so the
    /// comparison shows texture rather than flat background. The centre wins ties.
    /// </summary>
    internal (int X, int Y) DetailedRegion(int width, int height, CancellationToken cancellationToken)
    {
        var w = Plan.Source.Width;
        var h = Plan.Source.Height;
        var centre = ((w - width) / 2, (h - height) / 2);
        if (width >= w && height >= h) return centre;
        var luma = new int[w * h];
        for (var i = 0; i < luma.Length; i++)
        {
            var p = i * 4;
            luma[i] = (_sourceRgba[p] * 299 + _sourceRgba[p + 1] * 587 + _sourceRgba[p + 2] * 114) / 1000 * _sourceRgba[p + 3] / 255;
        }
        // Summed-area table of the detail, one row and column larger.
        var stride = w + 1;
        var sum = new long[stride * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            long row = 0;
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var detail = (x + 1 < w ? Math.Abs(luma[i] - luma[i + 1]) : 0) + (y + 1 < h ? Math.Abs(luma[i] - luma[i + w]) : 0);
                row += detail;
                sum[(y + 1) * stride + x + 1] = sum[y * stride + x + 1] + row;
            }
        }
        long Score(int x, int y) => sum[(y + height) * stride + x + width] - sum[y * stride + x + width] - sum[(y + height) * stride + x] + sum[y * stride + x];
        var best = centre;
        var bestScore = Score(centre.Item1, centre.Item2);
        for (var y = 0; y <= h - height; y += Math.Max(1, height / 4))
            for (var x = 0; x <= w - width; x += Math.Max(1, width / 4))
                if (Score(x, y) is var score && score > bestScore)
                    (best, bestScore) = ((x, y), score);
        return best;
    }

    internal MagickImage Image => _image ?? throw new ObjectDisposedException(nameof(UpscaledImage));

    public void Dispose()
    {
        _image?.Dispose();
        _image = null;
    }
}
