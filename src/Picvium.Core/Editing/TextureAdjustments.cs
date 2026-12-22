namespace Picvium.Core.Editing;

/// <summary>Edge-preserving denoise: amount controls blending/range; detail protection narrows the color range.</summary>
public sealed record NoiseReductionSettings(double Amount = 0, double Detail = 50)
{
    public void Validate()
    {
        EffectRange.Check(Amount, 0, 100, nameof(Amount));
        EffectRange.Check(Detail, 0, 100, nameof(Detail));
    }
}

/// <summary>Monochrome grain in source pixel coordinates; coordinate hashing makes processing order irrelevant.</summary>
public sealed record FilmGrainSettings(double Amount = 0, double Size = 1, uint Seed = 1337)
{
    public void Validate()
    {
        EffectRange.Check(Amount, 0, 100, nameof(Amount));
        EffectRange.Check(Size, 1, 10, nameof(Size));
    }

    public double NoiseAt(int x, int y)
    {
        var gx = (x + .5) / Size - .5; var gy = (y + .5) / Size - .5;
        var left = (int)Math.Floor(gx); var top = (int)Math.Floor(gy);
        var fx = gx - left; var fy = gy - top;
        var upper = Hash(left, top) * (1 - fx) + Hash(left + 1, top) * fx;
        var lower = Hash(left, top + 1) * (1 - fx) + Hash(left + 1, top + 1) * fx;
        return upper * (1 - fy) + lower * fy;
    }

    private double Hash(int x, int y)
    {
        unchecked
        {
            var hash = Seed ^ (uint)x * 0x9E3779B9u ^ (uint)y * 0x85EBCA6Bu;
            hash ^= hash >> 16; hash *= 0x7FEB352Du; hash ^= hash >> 15; hash *= 0x846CA68Bu; hash ^= hash >> 16;
            // Three uniform samples approximate bell-shaped grain while bounding every result to [-1,1].
            return ((hash & 1023) + ((hash >> 10) & 1023) + ((hash >> 20) & 1023)) / 1534.5 - 1;
        }
    }
}
