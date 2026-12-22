using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

/// <summary>Engine steps of the edit pipeline that are not plain pixel moves (T3, D-041).</summary>
public static partial class ImageEditing
{
    /// <summary>Adjusts Q16 RGB samples in bounded chunks; preserves source precision and every alpha value.</summary>
    internal static void AdjustColors(MagickImage image, ColorAdjustments adjustments, CancellationToken token)
    {
        var transform = new ColorAdjustmentTransform(adjustments);
        if (adjustments.IsNeutral) return;
        token.ThrowIfCancellationRequested();
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        using var pixels = image.GetPixels();
        var channels = (int)pixels.Channels;
        var red = (int)(pixels.GetChannelIndex(PixelChannel.Red) ?? throw new InvalidOperationException("No red channel."));
        var green = (int)(pixels.GetChannelIndex(PixelChannel.Green) ?? throw new InvalidOperationException("No green channel."));
        var blue = (int)(pixels.GetChannelIndex(PixelChannel.Blue) ?? throw new InvalidOperationException("No blue channel."));
        var alpha = pixels.GetChannelIndex(PixelChannel.Alpha);
        var rowsPerChunk = Math.Max(1, 65536 / checked((int)image.Width * channels * sizeof(ushort)));
        for (var y = 0; y < image.Height; y += rowsPerChunk)
        {
            token.ThrowIfCancellationRequested();
            var rows = Math.Min(rowsPerChunk, (int)image.Height - y);
            var values = pixels.GetArea(0, y, image.Width, (uint)rows)
                ?? throw new InvalidOperationException("The engine returned no pixel data.");
            for (var i = 0; i < values.Length; i += channels)
            {
                if (alpha is { } a && values[i + (int)a] == 0) continue;
                var (r, g, b) = transform.Apply(values[i + red] / 65535.0, values[i + green] / 65535.0, values[i + blue] / 65535.0);
                values[i + red] = Quantum(r); values[i + green] = Quantum(g); values[i + blue] = Quantum(b);
            }
            pixels.SetArea(0, y, image.Width, (uint)rows, values);
        }
    }

    private static ushort Quantum(double value) => (ushort)Math.Clamp((int)Math.Round(value * 65535), 0, 65535);

    internal static FilterType Filter(ResizeFilter filter) => filter switch
    {
        ResizeFilter.Lanczos => FilterType.Lanczos,
        ResizeFilter.Nearest => FilterType.Point,
        ResizeFilter.Bilinear => FilterType.Triangle,
        ResizeFilter.Bicubic => FilterType.Catrom,
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };

    /// <summary>Resamples packed 8-bit BGRA pixels with the selected export filter (default Lanczos).</summary>
    public static unsafe byte[] ResizeBgra(byte[] pixels, ImagePixelSize size, ImagePixelSize target,
        CancellationToken cancellationToken, ResizeFilter resampling = ResizeFilter.Lanczos)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(target.Width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(target.Height, 1);
        ImagingEngine.EnsureInitialized();
        using var image = new MagickImage();
        image.ReadPixels(pixels, new PixelReadSettings((uint)size.Width, (uint)size.Height, StorageType.Char, PixelMapping.BGRA));
        cancellationToken.ThrowIfCancellationRequested();
        image.FilterType = Filter(resampling);
        image.Resize(new MagickGeometry((uint)target.Width, (uint)target.Height) { IgnoreAspectRatio = true });
        var result = new byte[target.PixelCount * 4];
        fixed (byte* destination = result)
            PixelExport.CopyBgra(image, (nint)destination, target.Width * 4, cancellationToken);
        return result;
    }
}
