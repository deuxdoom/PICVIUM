using System.Globalization;
using ImageMagick;

namespace Picvium.Imaging;

/// <summary>Map still HDR input into the same Q16 sRGB working image used by viewing, editing and export.</summary>
internal static class HdrProcessing
{
    internal static ImageSourceInfo Normalize(MagickImage image, ImageFileFormat format, ImageSourceInfo source,
        Stream stream, ReadOnlySpan<byte> header, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var handling = SourceHdrHandling.None;
        if (format == ImageFileFormat.Jpeg)
            handling = UltraHdrJpeg.SelectSdrBase(image, stream, header, token);
        else if (format is ImageFileFormat.Heic or ImageFileFormat.Avif)
        {
            // The HEIF decoder exposes the primary item's nclx as heic:cicp and has already expanded
            // full/limited range YCbCr to RGB. Do not apply the YCbCr matrix or range expansion twice.
            handling = Classify(image.GetAttribute("heic:cicp"), out var primaries);
            if (handling is SourceHdrHandling.PqToSdr or SourceHdrHandling.HlgToSdr)
            {
                // Conflicting profiles are ambiguous. Prefer the established ICC path and prevent overwrite.
                if (image.ProfileNames.Any(n => n.Equals("icc", StringComparison.OrdinalIgnoreCase)
                    || n.Equals("icm", StringComparison.OrdinalIgnoreCase)) || image.ColorSpace != ColorSpace.sRGB)
                    handling = SourceHdrHandling.Unverified;
                else
                    MapPixels(image, handling, primaries, token);
            }
            if (handling != SourceHdrHandling.None)
            {
                // These values describe the HDR source. An SDR derivative must not advertise them.
                image.RemoveAttribute("heic:cicp");
                image.RemoveAttribute("heic:clli");
            }
        }
        return source with { HdrHandling = handling, ColorHandling = ImageColorManagement.Normalize(image, token) };
    }

    internal static SourceHdrHandling Classify(string? cicp, out int primaries)
    {
        primaries = 0;
        if (string.IsNullOrWhiteSpace(cicp) || cicp.Length > 48) return SourceHdrHandling.None;
        var fields = cicp.Split('/');
        if (fields.Length < 2 || fields[1] is not ("16" or "18")) return SourceHdrHandling.None;
        if (fields.Length != 4 || fields[3] is not ("0" or "1") || fields[2] is not ("0" or "1" or "2" or "5" or "6" or "9")
            || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out primaries) || primaries is not (1 or 9 or 12))
            return SourceHdrHandling.Unverified;
        return fields[1] == "16" ? SourceHdrHandling.PqToSdr : SourceHdrHandling.HlgToSdr;
    }

    // Lookup tables are created on the first applicable HDR decode. SDR startup never builds them.
    private static class Tables
    {
        internal static readonly double[] Pq = Build(PqNits);
        internal static readonly double[] Hlg = Build(HlgScene);
        internal static readonly ushort[] Srgb = Array.ConvertAll(Build(SrgbSignal),
            value => (ushort)Math.Clamp((int)Math.Round(value * 65535), 0, 65535));
        private static double[] Build(Func<double, double> convert)
        {
            var values = new double[65536];
            for (var i = 0; i < values.Length; i++) values[i] = convert(i / 65535.0);
            return values;
        }
    }

    // ITU-R BT.2100-3 tables 4 and 5. PQ returns absolute cd/m². HLG first inverts its camera OETF.
    internal static double PqNits(double signal)
    {
        var p = Math.Pow(signal, 32.0 / 2523);
        return 10000 * Math.Pow(Math.Max(p - 3424.0 / 4096, 0) / (2413.0 / 128 - 2392.0 / 128 * p), 16384.0 / 2610);
    }

    internal static double HlgScene(double signal)
        => signal <= .5 ? signal * signal / 3 : (Math.Exp((signal - .55991073) / .17883277) + .28466892) / 12;

    private static double SrgbSignal(double linear)
        => linear <= .0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - .055;

    // Fixed SDR rendering policy. BT.2408 diffuse white is 203 cd/m². A smooth shoulder has unit
    // slope at 60% of diffuse white and maps diffuse white to 80% linear SDR, leaving room above it.
    internal static double Tone(double nits)
    {
        var linear = nits / 203.0;
        return linear <= .6 ? linear : 1 - .16 / (linear - .2);
    }

    private static ushort Encode(double linear)
        => Tables.Srgb[Math.Clamp((int)Math.Round(linear * 65535), 0, 65535)];

    internal static void MapPixels(MagickImage image, SourceHdrHandling handling, int primaries, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var hlg = handling == SourceHdrHandling.HlgToSdr;
        var light = hlg ? Tables.Hlg : Tables.Pq;
        // ImageMagick 7.1.2's HEIF reader left-aligns 10/12-bit samples in a Q16 quantum.
        // Replicate the missing low bits before applying the transfer function so peak code is 1.0.
        var shift = image.Depth is 10 or 12 ? (int)image.Depth : 16;
        static int SignalIndex(int value, int bits) => Math.Min(65535, value + (value >> bits));
        image.ColorType = image.HasAlpha ? ColorType.TrueColorAlpha : ColorType.TrueColor;
        // The original depth is recorded in ImageSourceInfo. A tone curve generates intermediate
        // Q16 values even for 8-bit input, so lossless encoders must retain the working precision.
        image.Depth = 16;
        using var pixels = image.GetPixels();
        var channels = (int)pixels.Channels;
        var red = (int)pixels.GetChannelIndex(PixelChannel.Red)!.Value;
        var green = (int)pixels.GetChannelIndex(PixelChannel.Green)!.Value;
        var blue = (int)pixels.GetChannelIndex(PixelChannel.Blue)!.Value;
        var chunk = Math.Max(1, 65536 / checked((int)image.Width * channels * sizeof(ushort)));
        for (var y = 0; y < image.Height; y += chunk)
        {
            token.ThrowIfCancellationRequested();
            var rows = (uint)Math.Min(chunk, (int)image.Height - y);
            var values = pixels.GetArea(0, y, image.Width, rows)!;
            for (var i = 0; i < values.Length; i += channels)
            {
                var r = light[SignalIndex(values[i + red], shift)];
                var g = light[SignalIndex(values[i + green], shift)];
                var b = light[SignalIndex(values[i + blue], shift)];
                if (r == 0 && g == 0 && b == 0) continue;
                // Linear-light D65 conversion into BT.709/sRGB primaries (BT.2020 or Display P3).
                if (primaries == 9)
                    (r, g, b) = (1.660491*r - .587641*g - .072850*b, -.124550*r + 1.132900*g - .008350*b,
                        -.018151*r - .100579*g + 1.118730*b);
                else if (primaries == 12)
                    (r, g, b) = (1.224940*r - .224940*g, -.042057*r + 1.042057*g, -.019638*r - .078636*g + 1.098274*b);
                var luminance = .212639*r + .715169*g + .072192*b;
                // HLG reference display at 1000 cd/m² and system gamma 1.2. The common scale
                // factor cancels when chroma is divided by luminance below.
                var mapped = Tone(hlg ? 1000 * Math.Pow(luminance, 1.2) : luminance);
                var scale = mapped / luminance;
                var lo = Math.Min(r, Math.Min(g, b));
                var hi = Math.Max(r, Math.Max(g, b));
                // Compress chroma towards equal-luminance neutral when a colour crosses a gamut edge.
                if (lo < 0) scale = Math.Min(scale, mapped / (luminance - lo));
                if (hi > luminance) scale = Math.Min(scale, (1 - mapped) / (hi - luminance));
                values[i + red] = Encode(mapped + (r - luminance) * scale);
                values[i + green] = Encode(mapped + (g - luminance) * scale);
                values[i + blue] = Encode(mapped + (b - luminance) * scale);
            }
            pixels.SetArea(0, y, image.Width, rows, values);
        }
    }
}
