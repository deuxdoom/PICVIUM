using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

/// <summary>Display-sRGB input levels in 0..255 units; Q16 processing does not quantize to those units.</summary>
public sealed record LevelsSettings(double Black = 0, double White = 255, double Gamma = 1)
{
    public bool IsNeutral => Black == 0 && White == 255 && Gamma == 1;
    public void Validate()
    {
        EffectRange.Check(Black, 0, 254, nameof(Black));
        EffectRange.Check(White, 1, 255, nameof(White));
        EffectRange.Check(Gamma, .1, 4, nameof(Gamma));
        if (Black >= White) throw new ArgumentOutOfRangeException(nameof(White));
    }
    public double Apply(double value) => Math.Pow(Math.Clamp((value * 255 - Black) / (White - Black), 0, 1), 1 / Gamma);
}

/// <summary>Adaptive saturation: low chroma receives more adjustment; red/orange skin hues receive less.</summary>
public sealed record VibranceSettings(double Amount = 0)
{
    public void Validate() => EffectRange.Check(Amount, -100, 100, nameof(Amount));
    public (double R, double G, double B) Apply(double r, double g, double b)
    {
        if (Amount == 0) return (r, g, b);
        var maximum = Math.Max(r, Math.Max(g, b));
        var minimum = Math.Min(r, Math.Min(g, b));
        var saturation = maximum <= 0 ? 0 : (maximum - minimum) / maximum;
        var luma = .2126 * r + .7152 * g + .0722 * b;
        var skinProtection = r >= g && g >= b && r > b ? .5 : 1;
        var strength = Amount / 100 * (Amount > 0 ? (1 - saturation) * skinProtection : 1);
        return (Math.Clamp(luma + (r - luma) * (1 + strength), 0, 1),
            Math.Clamp(luma + (g - luma) * (1 + strength), 0, 1),
            Math.Clamp(luma + (b - luma) * (1 + strength), 0, 1));
    }
}

/// <summary>Counts visible pixels of the bounded display proxy; never invents full-resolution histogram data.</summary>
public sealed record RgbHistogram(int[] Red, int[] Green, int[] Blue, int SampleCount)
{
    public static RgbHistogram Compute(byte[] bgra, CancellationToken token)
    {
        if (bgra.Length % 4 != 0) throw new ArgumentException("Expected packed BGRA.", nameof(bgra));
        int[] red = new int[256], green = new int[256], blue = new int[256];
        var count = 0;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            if (i % 16384 == 0) token.ThrowIfCancellationRequested();
            if (bgra[i + 3] == 0) continue;
            blue[bgra[i]]++; green[bgra[i + 1]]++; red[bgra[i + 2]]++; count++;
        }
        return new(red, green, blue, count);
    }
}
