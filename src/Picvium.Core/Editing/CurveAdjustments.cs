using System.Collections.Immutable;

namespace Picvium.Core.Editing;

public readonly record struct CurvePoint(double X, double Y);

/// <summary>RGB master curve in normalized display sRGB. Piecewise linear segments cannot overshoot.</summary>
public sealed record CurveSettings
{
    public ImmutableArray<CurvePoint> Points { get; init; } = [new(0, 0), new(1, 1)];
    public bool IsNeutral => Points.All(point => point.X == point.Y);
    public void Validate()
    {
        if (Points.IsDefault || Points.Length is < 2 or > 32 || Points[0].X != 0 || Points[^1].X != 1)
            throw new ArgumentException("A curve requires ordered endpoints and at most 32 points.");
        var previous = -1.0;
        foreach (var point in Points)
        {
            EffectRange.Check(point.X, 0, 1, nameof(point.X)); EffectRange.Check(point.Y, 0, 1, nameof(point.Y));
            if (point.X <= previous) throw new ArgumentException("Curve inputs must be strictly increasing.");
            previous = point.X;
        }
    }
    public double Apply(double value)
    {
        value = Math.Clamp(value, 0, 1);
        for (var i = 1; i < Points.Length; i++)
            if (value <= Points[i].X)
            {
                var left = Points[i - 1]; var right = Points[i];
                return left.Y + (right.Y - left.Y) * (value - left.X) / (right.X - left.X);
            }
        return Points[^1].Y;
    }
}

/// <summary>Gaussian sigma in original image pixels. Zero is an exact identity.</summary>
public sealed record BlurSettings(double Radius = 0)
{
    public void Validate() => EffectRange.Check(Radius, 0, 100, nameof(Radius));
}
