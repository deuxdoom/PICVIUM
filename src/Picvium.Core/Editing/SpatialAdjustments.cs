using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

public sealed record VignetteSettings(double Amount = 0, double CenterX = .5, double CenterY = .5, double Radius = 1, double Feather = 50)
{
    public void Validate()
    {
        EffectRange.Check(Amount, -100, 100, nameof(Amount));
        EffectRange.Check(CenterX, 0, 1, nameof(CenterX)); EffectRange.Check(CenterY, 0, 1, nameof(CenterY));
        EffectRange.Check(Radius, .1, 2, nameof(Radius)); EffectRange.Check(Feather, 0, 100, nameof(Feather));
    }
    public (double R, double G, double B) Apply(double r, double g, double b, double x, double y)
    {
        if (Amount == 0) return (r, g, b);
        var dx = (x - CenterX) * 2; var dy = (y - CenterY) * 2;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        var inner = Radius * (1 - Feather / 100);
        var t = Feather == 0 ? (distance >= Radius ? 1 : 0) : Math.Clamp((distance - inner) / (Radius - inner), 0, 1);
        t = t * t * (3 - 2 * t);
        var strength = Amount / 100 * t;
        return strength >= 0 ? (r * (1 - strength), g * (1 - strength), b * (1 - strength))
            : (r + (1 - r) * -strength, g + (1 - g) * -strength, b + (1 - b) * -strength);
    }
}

/// <summary>Centered rotation. Auto crop maximizes an axis-aligned rectangle inside the rotated source.</summary>
public sealed record StraightenSettings(double Angle = 0, bool AutoCrop = true)
{
    public void Validate() => EffectRange.Check(Angle, -45, 45, nameof(Angle));
    public ImagePixelSize OutputSize(ImagePixelSize source)
    {
        Validate(); if (Angle == 0) return source;
        var radians = Math.Abs(Angle) * Math.PI / 180; var c = Math.Cos(radians); var s = Math.Sin(radians);
        if (!AutoCrop) return new((int)Math.Ceiling(source.Width * c + source.Height * s), (int)Math.Ceiling(source.Width * s + source.Height * c));
        var halfWidth = source.Width / 2.0; var halfHeight = source.Height / 2.0;
        var bestX = 0.0; var bestY = 0.0;
        void Candidate(double x, double y)
        {
            if (x <= 0 || y <= 0 || c * x + s * y > halfWidth + 1e-7 || s * x + c * y > halfHeight + 1e-7) return;
            if (x * y > bestX * bestY) { bestX = x; bestY = y; }
        }
        // Product maxima on each linear boundary, and their intersection, cover this convex feasible region.
        Candidate(halfWidth / (2 * c), halfWidth / (2 * s));
        Candidate(halfHeight / (2 * s), halfHeight / (2 * c));
        var determinant = c * c - s * s;
        if (determinant > 1e-10) Candidate((halfWidth * c - halfHeight * s) / determinant, (halfHeight * c - halfWidth * s) / determinant);
        return new(Math.Max(1, (int)Math.Floor(bestX * 2 + 1e-8)), Math.Max(1, (int)Math.Floor(bestY * 2 + 1e-8)));
    }
}
