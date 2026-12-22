namespace Picvium.Imaging;

/// <summary>Header-level limits checked before any pixel is decoded (decompression-bomb guard).</summary>
public sealed record ImageDecodeLimits(int MaxDimension, long MaxPixels)
{
    /// <summary>65 535 px per side (JPEG maximum) and 400 MP in total (about 3.2 GB of Q16 pixels).</summary>
    public static ImageDecodeLimits Default { get; } = new(65_535, 400_000_000);
}
