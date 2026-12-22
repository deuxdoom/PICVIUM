using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

/// <summary>One reversible global adjustment in display sRGB. Alpha is never adjusted.</summary>
public sealed record ColorAdjustments
{
    public double Exposure { get; init; }
    public double Brightness { get; init; }
    public double Contrast { get; init; }
    public double Gamma { get; init; } = 1;
    public double Hue { get; init; }
    public double Saturation { get; init; }
    public double Lightness { get; init; }
    public double Temperature { get; init; }
    public double Tint { get; init; }

    public bool IsNeutral => Exposure == 0 && Brightness == 0 && Contrast == 0 && Gamma == 1
        && Hue == 0 && Saturation == 0 && Lightness == 0 && Temperature == 0 && Tint == 0;

    public void Validate()
    {
        static void Range(double value, double minimum, double maximum, string name)
        {
            if (!double.IsFinite(value) || value < minimum || value > maximum)
                throw new ArgumentOutOfRangeException(name);
        }
        Range(Exposure, -5, 5, nameof(Exposure));
        Range(Gamma, 0.1, 4, nameof(Gamma));
        Range(Hue, -180, 180, nameof(Hue));
        Range(Brightness, -100, 100, nameof(Brightness));
        Range(Contrast, -100, 100, nameof(Contrast));
        Range(Saturation, -100, 100, nameof(Saturation));
        Range(Lightness, -100, 100, nameof(Lightness));
        Range(Temperature, -100, 100, nameof(Temperature));
        Range(Tint, -100, 100, nameof(Tint));
    }
}

/// <summary>The same normalized transform is used for 8-bit preview and full-precision export.</summary>
public sealed class ColorAdjustmentTransform
{
    private readonly ColorAdjustments _settings;
    private readonly double _exposure, _contrast, _red, _green, _blue;

    public ColorAdjustmentTransform(ColorAdjustments settings)
    {
        settings.Validate();
        _settings = settings;
        _exposure = Math.Pow(2, settings.Exposure);
        var contrast = settings.Contrast / 100;
        _contrast = (1 + contrast) / Math.Max(1 - contrast, 0.000001);
        _red = Math.Pow(2, settings.Temperature / 200 + settings.Tint / 400);
        _green = Math.Pow(2, -settings.Tint / 200);
        _blue = Math.Pow(2, -settings.Temperature / 200 + settings.Tint / 400);
    }

    public (double R, double G, double B) Apply(double r, double g, double b)
    {
        if (_settings.IsNeutral) return (r, g, b);
        r = Tone(r, _red); g = Tone(g, _green); b = Tone(b, _blue);
        if (_settings.Hue == 0 && _settings.Saturation == 0 && _settings.Lightness == 0) return (r, g, b);
        return HueSaturation(r, g, b, _settings.Hue, _settings.Saturation / 100, _settings.Lightness / 100);
    }

    private double Tone(double value, double balance)
    {
        if (_settings.Exposure != 0)
        {
            var linear = value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            linear *= _exposure;
            value = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        }
        value = ((value * balance + _settings.Brightness / 100) - 0.5) * _contrast + 0.5;
        value = Math.Clamp(value, 0, 1);
        return _settings.Gamma == 1 ? value : Math.Pow(value, 1 / _settings.Gamma);
    }

    // Adapted from PhotoCraft compose/adjust.rs (hue_saturation, rgb_to_hsl, hsl_to_rgb),
    // commit 54f4baf6f96fd42a5ad0873fc162b862cc7b7a4f; MIT. Copyright (c) 2026
    // ArtCraft Team and the PhotoCraft contributors. See licenses/photocraft/LICENSE-MIT.txt.
    private static (double R, double G, double B) HueSaturation(double r, double g, double b, double hue, double saturation, double lightness)
    {
        double Lighten(double value) => lightness > 0 ? value + (1 - value) * lightness : value * (1 + lightness);
        r = Lighten(r); g = Lighten(g); b = Lighten(b);
        var maximum = Math.Max(r, Math.Max(g, b));
        var minimum = Math.Min(r, Math.Min(g, b));
        var light = (maximum + minimum) / 2;
        var delta = maximum - minimum;
        if (delta < 1e-12) return (light, light, light);
        var sat = light > 0.5 ? delta / (2 - maximum - minimum) : delta / (maximum + minimum);
        var h = maximum == r ? (g - b) / delta : maximum == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
        h = Wrap(h / 6 + hue / 360);
        sat = Math.Clamp(saturation > 0 ? sat / Math.Max(1 - saturation, 1.0 / 512) : sat * (1 + saturation), 0, 1);
        var q = light < 0.5 ? light * (1 + sat) : light + sat - light * sat;
        var p = 2 * light - q;
        double Channel(double offset)
        {
            var t = Wrap(offset);
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q
                : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }
        return (Channel(h + 1.0 / 3), Channel(h), Channel(h - 1.0 / 3));
    }

    private static double Wrap(double value) => value - Math.Floor(value);

    public byte[] ApplyBgra(byte[] source, ImagePixelSize size, CancellationToken token)
    {
        if (size.IsEmpty) throw new ArgumentOutOfRangeException(nameof(size));
        var length = checked((int)(size.PixelCount * 4));
        ArgumentOutOfRangeException.ThrowIfLessThan(source.Length, length);
        var result = source.AsSpan(0, length).ToArray();
        for (var i = 0; i < length; i += 4)
        {
            if ((i & 0x3FFF) == 0) token.ThrowIfCancellationRequested();
            if (source[i + 3] == 0) continue;
            var (r, g, b) = Apply(source[i + 2] / 255.0, source[i + 1] / 255.0, source[i] / 255.0);
            result[i] = Quantize(b); result[i + 1] = Quantize(g); result[i + 2] = Quantize(r);
        }
        return result;
    }

    private static byte Quantize(double value) => (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);
}
