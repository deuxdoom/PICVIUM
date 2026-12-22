namespace Picvium.Core.Imaging;

/// <summary>The two Real-ESRGAN models of the AI upscale (D-075). Both infer at 4×.</summary>
public enum UpscaleModel
{
    /// <summary>realesrgan-x4plus: photos and general images.</summary>
    Photo,
    /// <summary>realesrgan-x4plus-anime: illustrations, drawings and anime.</summary>
    Illustration,
}

/// <summary>
/// Steps and size limits of one AI upscale, as ImageUpscaler processes them (UpscalePipeline/UpscalePreflight, D-075):
/// every step is one 4× inference; a 2× step reduces that result with Lanczos, and 8× is a 2× step followed by a 4× step.
/// </summary>
public sealed record UpscalePlan
{
    /// <summary>Largest working frame, in pixels.</summary>
    public const long MaximumPixels = 48_000_000;

    /// <summary>Largest working frame side, in pixels.</summary>
    public const int MaximumSide = 32_768;

    /// <summary>The offered scales; other values are not processed.</summary>
    public static IReadOnlyList<int> Scales { get; } = [2, 4, 8];

    private UpscalePlan(ImagePixelSize source, int scale, IReadOnlyList<int> steps, ImagePixelSize working)
    {
        Source = source;
        Scale = scale;
        Steps = steps;
        Output = new ImagePixelSize(source.Width * scale, source.Height * scale);
        LargestWorking = working;
    }

    public ImagePixelSize Source { get; }

    public int Scale { get; }

    /// <summary>The scale of each step: [2], [4] or [2, 4].</summary>
    public IReadOnlyList<int> Steps { get; }

    public ImagePixelSize Output { get; }

    /// <summary>
    /// The biggest frame the steps hold: the 4× inference result for 2× and 4×, the final frame for 8×.
    /// It is what the limits apply to.
    /// </summary>
    public ImagePixelSize LargestWorking { get; }

    /// <summary>Returns null when the scale is not offered, the source is empty, or a working frame exceeds the limits.</summary>
    public static UpscalePlan? Create(ImagePixelSize source, int scale)
    {
        if (!Scales.Contains(scale) || source.IsEmpty)
            return null;
        var factor = scale == 8 ? 8L : 4L;
        // Sides first, so the product cannot overflow.
        if (source.Width * factor > MaximumSide || source.Height * factor > MaximumSide
            || source.PixelCount * factor * factor > MaximumPixels)
            return null;
        var working = new ImagePixelSize((int)(source.Width * factor), (int)(source.Height * factor));
        return new UpscalePlan(source, scale, scale == 8 ? [2, 4] : [scale], working);
    }
}
