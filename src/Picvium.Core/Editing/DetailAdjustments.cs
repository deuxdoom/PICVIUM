namespace Picvium.Core.Editing;

/// <summary>Unsharp mask: amount percent, Gaussian sigma in source pixels, threshold percent of luminance.</summary>
public sealed record SharpenSettings(double Amount = 0, double Radius = 1, double Threshold = 0)
{
    public void Validate()
    {
        EffectRange.Check(Amount, 0, 300, nameof(Amount));
        EffectRange.Check(Radius, 0.1, 10, nameof(Radius));
        EffectRange.Check(Threshold, 0, 100, nameof(Threshold));
    }
}

/// <summary>Normalized Rec.709 display-sRGB luma weights. All-zero weights deliberately produce black.</summary>
public sealed record BlackWhiteSettings(double Red = 21.26, double Green = 71.52, double Blue = 7.22)
{
    public void Validate()
    {
        EffectRange.Check(Red, 0, 100, nameof(Red));
        EffectRange.Check(Green, 0, 100, nameof(Green));
        EffectRange.Check(Blue, 0, 100, nameof(Blue));
    }
}

internal static class EffectRange
{
    public static void Check(double value, double minimum, double maximum, string name)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum) throw new ArgumentOutOfRangeException(name);
    }
}
