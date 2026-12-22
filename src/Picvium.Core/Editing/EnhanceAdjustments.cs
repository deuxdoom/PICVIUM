namespace Picvium.Core.Editing;

/// <summary>Smooth display-luminance masks. Positive shadows lift; positive highlights recover bright tones.</summary>
public sealed record ShadowsHighlightsSettings(double Shadows = 0, double Highlights = 0)
{
    public bool IsNeutral => Shadows == 0 && Highlights == 0;
    public void Validate()
    {
        EffectRange.Check(Shadows, -100, 100, nameof(Shadows));
        EffectRange.Check(Highlights, -100, 100, nameof(Highlights));
    }

    // A monotone, endpoint-preserving curve without a spatial edge mask (and therefore without spatial halos).
    public double Apply(double luminance) => luminance + .9 * luminance * (1 - luminance)
        * (Shadows / 100 * Math.Pow(1 - luminance, 2) - Highlights / 100 * luminance * luminance);
}

/// <summary>Mid-radius local contrast, bounded in highlights/shadows and across strong edges.</summary>
public sealed record ClaritySettings(double Amount = 0, double Radius = 24)
{
    public void Validate()
    {
        EffectRange.Check(Amount, -100, 100, nameof(Amount));
        EffectRange.Check(Radius, 5, 100, nameof(Radius));
    }
}

/// <summary>Deterministic full-input histogram tone mapping and conservative neutral-pixel color balance.</summary>
public sealed record AutoEnhanceSettings(double Amount = 0)
{
    public void Validate() => EffectRange.Check(Amount, 0, 100, nameof(Amount));
}

public static class LuminanceTone
{
    public static double Of(double r, double g, double b) => .2126 * r + .7152 * g + .0722 * b;

    /// <summary>Move along the RGB-to-black/white line: preserves hue, avoids per-channel clipping.</summary>
    public static (double R, double G, double B) Map(double r, double g, double b, double target)
    {
        var y = Of(r, g, b); target = Math.Clamp(target, 0, 1);
        if (target == y) return (r, g, b);
        if (target < y)
        {
            var scale = target / y;
            return (r * scale, g * scale, b * scale);
        }
        var lift = (target - y) / (1 - y);
        return (r + (1 - r) * lift, g + (1 - g) * lift, b + (1 - b) * lift);
    }
}
