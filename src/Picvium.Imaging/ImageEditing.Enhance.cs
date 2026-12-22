using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging;

public static partial class ImageEditing
{
    internal static void ShadowsHighlights(MagickImage image, ShadowsHighlightsSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.IsNeutral) return;
        TransformRgb(image, null, (r, g, b, _, _, _) =>
            LuminanceTone.Map(r, g, b, settings.Apply(LuminanceTone.Of(r, g, b))), token);
    }

    internal static void Clarity(MagickImage image, ClaritySettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.Amount == 0) return;
        using var blurred = (MagickImage)image.Clone();
        // A medium-radius base does not need high-frequency source samples. Reduce the reference first,
        // blur at <=4px sigma, then interpolate the base to the source grid. Work stays bounded at large radii.
        var scale = Math.Min(1, 4 / settings.Radius);
        blurred.FilterType = FilterType.Triangle;
        blurred.Resize(new MagickGeometry((uint)Math.Max(1, Math.Round(image.Width * scale)),
            (uint)Math.Max(1, Math.Round(image.Height * scale))) { IgnoreAspectRatio = true });
        token.ThrowIfCancellationRequested();
        GaussianBlur(blurred, new(settings.Radius * scale), token);
        blurred.Resize(new MagickGeometry(image.Width, image.Height) { IgnoreAspectRatio = true });
        token.ThrowIfCancellationRequested();
        TransformRgb(image, blurred, (r, g, b, br, bg, bb) =>
        {
            var y = LuminanceTone.Of(r, g, b);
            var detail = y - LuminanceTone.Of(br, bg, bb);
            // Medium-scale contrast with a soft ceiling, midtone mask and strong-edge attenuation.
            // Unlike unsharp mask this cannot keep amplifying a hard edge or clip individual RGB channels.
            var delta = .12 * settings.Amount / 100 * 4 * y * (1 - y)
                * Math.Tanh(detail / .08) * Math.Exp(-detail * detail / .02);
            return LuminanceTone.Map(r, g, b, y + delta);
        }, token);
    }

    internal static void AutoEnhance(MagickImage image, AutoEnhanceSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.Amount == 0) return;
        var stats = AnalyzeEnhancement(image, token);
        if (stats is null) return;
        var (black, white, exponent, redGain, greenGain, blueGain) = stats.Value;
        var strength = settings.Amount / 100;
        TransformRgb(image, null, (r, g, b, _, _, _) =>
        {
            var balancedR = Math.Clamp(r * redGain, 0, 1);
            var balancedG = Math.Clamp(g * greenGain, 0, 1);
            var balancedB = Math.Clamp(b * blueGain, 0, 1);
            var y = LuminanceTone.Of(balancedR, balancedG, balancedB);
            var target = Math.Pow(Math.Clamp((y - black) / (white - black), 0, 1), exponent);
            var mapped = LuminanceTone.Map(balancedR, balancedG, balancedB, target);
            return (r + strength * (mapped.R - r), g + strength * (mapped.G - g), b + strength * (mapped.B - b));
        }, token);
    }

    // Alpha-weighted 4096-bin luminance histogram and low-chroma midtone statistics from the actual Q16 input.
    // O(4096) managed storage and bounded row reads; invisible RGB cannot influence the result.
    private static (double Black, double White, double Exponent, double R, double G, double B)? AnalyzeEnhancement(MagickImage image, CancellationToken token)
    {
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        using var pixels = image.GetPixels();
        var channels = (int)pixels.Channels;
        var red = (int)pixels.GetChannelIndex(PixelChannel.Red)!.Value;
        var green = (int)pixels.GetChannelIndex(PixelChannel.Green)!.Value;
        var blue = (int)pixels.GetChannelIndex(PixelChannel.Blue)!.Value;
        var alpha = pixels.GetChannelIndex(PixelChannel.Alpha);
        var histogram = new double[4096];
        double mass = 0, neutralMass = 0, sumR = 0, sumG = 0, sumB = 0;
        for (var y = 0; y < image.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = pixels.GetArea(0, y, image.Width, 1)!;
            for (var i = 0; i < row.Length; i += channels)
            {
                var weight = alpha is { } a ? row[i + (int)a] / 65535.0 : 1;
                if (weight == 0) continue;
                var r = row[i + red] / 65535.0; var g = row[i + green] / 65535.0; var b = row[i + blue] / 65535.0;
                var luminance = LuminanceTone.Of(r, g, b);
                histogram[Math.Clamp((int)Math.Round(luminance * 4095), 0, 4095)] += weight; mass += weight;
                var maximum = Math.Max(r, Math.Max(g, b)); var minimum = Math.Min(r, Math.Min(g, b));
                if (luminance is > .05 and < .95 && maximum - minimum <= maximum * .25)
                { neutralMass += weight; sumR += r * weight; sumG += g * weight; sumB += b * weight; }
            }
        }
        if (mass == 0) return null;
        double Percentile(double fraction)
        {
            double sum = 0;
            for (var i = 0; i < histogram.Length; i++) { sum += histogram[i]; if (sum >= mass * fraction) return i / 4095.0; }
            return 1;
        }
        var low = Percentile(.005); var high = Percentile(.995);
        // Do not force an almost uniform image (or a single swatch) to black/white or neutral gray.
        if (high - low < .05) return null;
        var black = Math.Min(.08, low); var white = Math.Max(.92, high);
        var median = Math.Clamp((Percentile(.5) - black) / (white - black), .01, .99);
        var exponent = Math.Clamp(Math.Log(.5) / Math.Log(median), .85, 1.18);
        double rg = 1, gg = 1, bg = 1;
        if (neutralMass >= mass * .05)
        {
            var mean = (sumR + sumG + sumB) / 3;
            rg = Math.Clamp(mean / sumR, .94, 1.06); gg = Math.Clamp(mean / sumG, .94, 1.06); bg = Math.Clamp(mean / sumB, .94, 1.06);
        }
        return (black, white, exponent, rg, gg, bg);
    }
}
