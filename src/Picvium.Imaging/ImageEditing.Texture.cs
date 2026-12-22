using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging;

public static partial class ImageEditing
{
    internal static void FilmGrain(MagickImage image, FilmGrainSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.Amount == 0) return;
        TransformRgb(image, null, null, token, (r, g, b, x, y) =>
        {
            var luminance = LuminanceTone.Of(r, g, b);
            var delta = .18 * settings.Amount / 100 * settings.NoiseAt(x, y) * 4 * luminance * (1 - luminance);
            return LuminanceTone.Map(r, g, b, luminance + delta);
        });
    }

    internal static void NoiseReduction(MagickImage image, NoiseReductionSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.Amount == 0) return;
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        using var horizontal = (MagickImage)image.Clone();
        // Detach ImageMagick's shared pixel cache before holding source/target pixel views together.
        // Adding zero changes no Q16 samples, including invisible RGB and alpha.
        horizontal.Evaluate(Channels.RGB, EvaluateOperator.Add, 0);
        token.ThrowIfCancellationRequested();
        var sigma = (.012 + .12 * settings.Amount / 100) * (1 - .9 * settings.Detail / 100);
        var range = new double[1024];
        for (var i = 0; i < range.Length; i++) range[i] = Math.Exp(-.5 * Math.Pow(i * 64 / 65535.0 / sigma, 2));
        BilateralPass(image, horizontal, range, true, 1, token);
        BilateralPass(horizontal, image, range, false, settings.Amount / 100, token);
    }

    // Separable 5-tap bilateral approximation. Color-distance weights preserve edges; visibility weights
    // exclude invisible RGB. One native clone plus a five-row ring buffer, independent of image height.
    private static void BilateralPass(MagickImage source, MagickImage target, double[] range, bool horizontal, double blend, CancellationToken token)
    {
        using var input = source.GetPixels(); using var output = target.GetPixels();
        var width = (int)source.Width; var height = (int)source.Height; var channels = (int)input.Channels;
        var red = (int)input.GetChannelIndex(PixelChannel.Red)!.Value;
        var green = (int)input.GetChannelIndex(PixelChannel.Green)!.Value;
        var blue = (int)input.GetChannelIndex(PixelChannel.Blue)!.Value;
        var alpha = input.GetChannelIndex(PixelChannel.Alpha);
        if (input.Channels != output.Channels)
            throw new InvalidOperationException($"Denoise channel mismatch: {input.Channels}/{output.Channels}, {source.ColorType}/{target.ColorType}.");
        double[] spatial = [.2780373, .726149, 1, .726149, .2780373];
        var ring = new ushort[5][]; int[] cached = [-1, -1, -1, -1, -1];
        ushort[] Row(int y)
        {
            var slot = y % 5;
            if (cached[slot] != y) { ring[slot] = input.GetArea(0, y, source.Width, 1)!; cached[slot] = y; }
            return ring[slot];
        }
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            if (!horizontal) for (var offset = -2; offset <= 2; offset++) Row(Math.Clamp(y + offset, 0, height - 1));
            var row = Row(y); var result = output.GetArea(0, y, source.Width, 1)!;
            for (var x = 0; x < width; x++)
            {
                var i = x * channels;
                if (alpha is { } a && row[i + (int)a] == 0) continue;
                double sum = 0, sumR = 0, sumG = 0, sumB = 0;
                for (var offset = -2; offset <= 2; offset++)
                {
                    var other = horizontal ? row : ring[Math.Clamp(y + offset, 0, height - 1) % 5];
                    var j = (horizontal ? Math.Clamp(x + offset, 0, width - 1) : x) * channels;
                    var visibility = alpha is { } aa ? other[j + (int)aa] / 65535.0 : 1;
                    if (visibility == 0) continue;
                    var distance = Math.Max(Math.Abs(row[i + red] - other[j + red]),
                        Math.Max(Math.Abs(row[i + green] - other[j + green]), Math.Abs(row[i + blue] - other[j + blue]))) >> 6;
                    var weight = spatial[offset + 2] * range[distance] * visibility;
                    sum += weight; sumR += other[j + red] * weight; sumG += other[j + green] * weight; sumB += other[j + blue] * weight;
                }
                if (sum == 0) continue;
                result[i + red] = (ushort)Math.Clamp(Math.Round(result[i + red] + blend * (sumR / sum - result[i + red])), 0, 65535);
                result[i + green] = (ushort)Math.Clamp(Math.Round(result[i + green] + blend * (sumG / sum - result[i + green])), 0, 65535);
                result[i + blue] = (ushort)Math.Clamp(Math.Round(result[i + blue] + blend * (sumB / sum - result[i + blue])), 0, 65535);
            }
            output.SetArea(0, y, source.Width, 1, result);
        }
    }
}
