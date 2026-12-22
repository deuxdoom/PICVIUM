using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging;

public static partial class ImageEditing
{
    internal static void BlackWhite(MagickImage image, BlackWhiteSettings settings, CancellationToken token)
    {
        settings.Validate();
        var sum = settings.Red + settings.Green + settings.Blue;
        var divisor = Math.Max(sum, 1e-12);
        TransformRgb(image, null, (r, g, b, _, _, _) =>
        {
            var gray = (r * settings.Red + g * settings.Green + b * settings.Blue) / divisor;
            return (gray, gray, gray);
        }, token);
    }

    internal static void Sharpen(MagickImage image, SharpenSettings settings, CancellationToken token)
    {
        settings.Validate();
        if (settings.Amount == 0) return;
        using var blurred = (MagickImage)image.Clone();
        // RGBA Gaussian weights colors by visibility itself; manually associating again darkens the reference.
        // https://usage.imagemagick.org/blur/#blur_channel
        blurred.Progress += (_, e) => e.Cancel = token.IsCancellationRequested;
        try { blurred.GaussianBlur(0, settings.Radius, Channels.RGBA); }
        catch (MagickException) when (token.IsCancellationRequested) { token.ThrowIfCancellationRequested(); throw; }
        token.ThrowIfCancellationRequested();
        TransformRgb(image, blurred, (r, g, b, br, bg, bb) =>
        {
            var detail = .2126 * (r - br) + .7152 * (g - bg) + .0722 * (b - bb);
            if (Math.Abs(detail) < settings.Threshold / 100) return (r, g, b);
            detail *= settings.Amount / 100;
            return (r + detail, g + detail, b + detail);
        }, token);
    }

    // Bounded row chunks preserve Q16 source samples and alpha; only a spatial filter needs a native clone.
    private static void TransformRgb(MagickImage image, MagickImage? reference,
        Func<double, double, double, double, double, double, (double R, double G, double B)>? transform, CancellationToken token,
        Func<double, double, double, int, int, (double R, double G, double B)>? spatial = null)
    {
        token.ThrowIfCancellationRequested();
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        if (reference is not null) reference.ColorType = image.ColorType;
        using var pixels = image.GetPixels();
        using var other = reference?.GetPixels();
        var channels = (int)pixels.Channels;
        var red = (int)pixels.GetChannelIndex(PixelChannel.Red)!.Value;
        var green = (int)pixels.GetChannelIndex(PixelChannel.Green)!.Value;
        var blue = (int)pixels.GetChannelIndex(PixelChannel.Blue)!.Value;
        var alpha = pixels.GetChannelIndex(PixelChannel.Alpha);
        var chunk = Math.Max(1, 65536 / checked((int)image.Width * channels * sizeof(ushort)));
        for (var y = 0; y < image.Height; y += chunk)
        {
            token.ThrowIfCancellationRequested();
            var rows = (uint)Math.Min(chunk, (int)image.Height - y);
            var values = pixels.GetArea(0, y, image.Width, rows)!;
            var blurred = other?.GetArea(0, y, image.Width, rows);
            for (var i = 0; i < values.Length; i += channels)
            {
                if (alpha is { } a && values[i + (int)a] == 0) continue;
                var (r, g, b) = spatial is not null
                    ? spatial(values[i + red] / 65535.0, values[i + green] / 65535.0, values[i + blue] / 65535.0,
                        i / channels % (int)image.Width, y + i / channels / (int)image.Width)
                    : transform!(values[i + red] / 65535.0, values[i + green] / 65535.0, values[i + blue] / 65535.0,
                    blurred is null ? 0 : blurred[i + red] / 65535.0, blurred is null ? 0 : blurred[i + green] / 65535.0,
                    blurred is null ? 0 : blurred[i + blue] / 65535.0);
                values[i + red] = Quantum(r); values[i + green] = Quantum(g); values[i + blue] = Quantum(b);
            }
            pixels.SetArea(0, y, image.Width, rows, values);
        }
    }
}
