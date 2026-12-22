using System.Collections.Immutable;
using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

/// <summary>Integer sample/brush coordinates in the image after all preceding geometry steps.</summary>
public readonly record struct LocalEditPoint(int X, int Y)
{
    internal void Validate()
    {
        if (X < 0 || Y < 0 || X >= 65535 || Y >= 65535) throw new ArgumentOutOfRangeException(nameof(LocalEditPoint));
    }
    public bool IsInside(ImagePixelSize size) => X >= 0 && Y >= 0 && X < size.Width && Y < size.Height;
}

public readonly record struct RepairDab(LocalEditPoint Source, LocalEditPoint Target);

/// <summary>A rectangle in the current image and 1..20 percent of its shorter side; geometry is never changed.</summary>
public sealed record RegionEffectSettings(PixelRect Area, double Strength = RegionEffectSettings.DefaultStrength)
{
    public const double MinimumStrength = 1;
    public const double MaximumStrength = 20;
    public const double DefaultStrength = 10;

    public void Validate()
    {
        if (Area.X < 0 || Area.Y < 0 || Area.Width < 1 || Area.Height < 1
            || (long)Area.X + Area.Width > 65535 || (long)Area.Y + Area.Height > 65535)
            throw new ArgumentOutOfRangeException(nameof(Area));
        EffectRange.Check(Strength, MinimumStrength, MaximumStrength, nameof(Strength));
    }
}

/// <summary>Only red-dominant pixels in explicitly chosen feathered circular regions are changed.</summary>
public sealed record RedEyeSettings
{
    public ImmutableArray<LocalEditPoint> Centers { get; init; } = [];
    public double Radius { get; init; } = 12;
    public double Amount { get; init; } = 100;
    public double Threshold { get; init; } = 1.5;
    public double Feather { get; init; } = 50;
    public bool IsNeutral => Amount == 0 || Centers.IsDefaultOrEmpty;
    public void Validate()
    {
        LocalBrush.Validate(Radius, Amount, Feather);
        EffectRange.Check(Threshold, 1, 3, nameof(Threshold));
        if (Centers.IsDefault || Centers.Length > LocalBrush.MaxDabs) throw new ArgumentException("Invalid eye regions.");
        foreach (var center in Centers) center.Validate();
    }
}

/// <summary>Feathered sample cloning from an immutable input. It transfers real source texture and preserves target alpha.</summary>
public sealed record SpotRepairSettings
{
    public ImmutableArray<RepairDab> Dabs { get; init; } = [];
    public double Radius { get; init; } = 16;
    public double Amount { get; init; } = 100;
    public double Feather { get; init; } = 50;
    public bool IsNeutral => Amount == 0 || Dabs.IsDefaultOrEmpty;
    public void Validate()
    {
        LocalBrush.Validate(Radius, Amount, Feather);
        if (Dabs.IsDefault || Dabs.Length > LocalBrush.MaxDabs) throw new ArgumentException("Invalid repair dabs.");
        foreach (var dab in Dabs) { dab.Source.Validate(); dab.Target.Validate(); }
    }
}

public static class LocalBrush
{
    public const int MaxDabs = 1024;
    internal static void Validate(double radius, double amount, double feather)
    {
        EffectRange.Check(radius, 1, 256, nameof(radius));
        EffectRange.Check(amount, 0, 100, nameof(amount));
        EffectRange.Check(feather, 0, 100, nameof(feather));
    }

    /// <summary>A continuous circular mask. Outside samples are exactly unchanged.</summary>
    public static double Weight(double distance, double radius, double feather)
    {
        if (distance >= radius) return 0;
        var inner = radius * (1 - feather / 100);
        if (distance <= inner) return 1;
        var t = (radius - distance) / (radius - inner);
        return t * t * (3 - 2 * t);
    }

    public static PixelRect Bounds(LocalEditPoint center, double radius, ImagePixelSize size)
    {
        var x = Math.Max(0, center.X - (int)Math.Ceiling(radius));
        var y = Math.Max(0, center.Y - (int)Math.Ceiling(radius));
        var right = Math.Min(size.Width, center.X + (int)Math.Ceiling(radius) + 1);
        var bottom = Math.Min(size.Height, center.Y + (int)Math.Ceiling(radius) + 1);
        return new(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }
}
