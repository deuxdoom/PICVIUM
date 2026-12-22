using ImageMagick;

namespace Picvium.Imaging.Upscale;

internal sealed record IntegrityMetrics(double ColorError, double NeighborNoise);

/// <summary>
/// Rejects grossly damaged inference results (ImageUpscaler Imaging/OutputIntegrity.cs, D-075). Not a quality ranking:
/// it catches broken drivers and corrupt outputs that would otherwise be saved as a result.
/// </summary>
internal static class OutputIntegrity
{
    /// <summary>
    /// Alpha-weighted mean color difference of 256 px wide triangle reductions, and the mean neighbour difference of the
    /// output's central 512×512 at full resolution (checker-like noise is not averaged away), both 0–1.
    /// </summary>
    internal static IntegrityMetrics Measure(MagickImage reference, MagickImage output)
    {
        using var smallSource = (MagickImage)reference.Clone();
        using var smallOutput = (MagickImage)output.Clone();
        var width = Math.Min(reference.Width, 256U);
        var height = Math.Max(1U, (uint)Math.Round(reference.Height * (double)width / reference.Width));
        smallSource.FilterType = smallOutput.FilterType = FilterType.Triangle;
        smallSource.Resize(new MagickGeometry(width, height) { IgnoreAspectRatio = true });
        smallOutput.Resize(new MagickGeometry(width, height) { IgnoreAspectRatio = true });
        using var sourcePixels = smallSource.GetPixels();
        using var outputPixels = smallOutput.GetPixels();
        var a = sourcePixels.ToByteArray(PixelMapping.RGBA)!;
        var b = outputPixels.ToByteArray(PixelMapping.RGBA)!;
        double error = 0, weight = 0;
        for (var i = 0; i < a.Length; i += 4)
        {
            var alpha = a[i + 3] / 255.0;
            for (var channel = 0; channel < 3; channel++) error += Math.Abs(a[i + channel] - b[i + channel]) * alpha;
            weight += alpha * 3;
        }
        using var texture = (MagickImage)output.Clone();
        var cropWidth = Math.Min(512U, output.Width);
        var cropHeight = Math.Min(512U, output.Height);
        texture.Crop(new MagickGeometry((int)((output.Width - cropWidth) / 2), (int)((output.Height - cropHeight) / 2), cropWidth, cropHeight));
        texture.ResetPage();
        using var texturePixels = texture.GetPixels();
        var data = texturePixels.ToByteArray(PixelMapping.RGBA)!;
        double noise = 0;
        long comparisons = 0;
        for (var y = 0; y < cropHeight; y++)
            for (var x = 0; x + 1 < cropWidth; x++)
            {
                var i = checked((int)((y * cropWidth + x) * 4));
                for (var c = 0; c < 3; c++) { noise += Math.Abs(data[i + c] - data[i + 4 + c]); comparisons++; }
            }
        return new(error / Math.Max(weight, 1) / 255, noise / Math.Max(comparisons, 1) / 255);
    }

    /// <summary>ImageUpscaler's thresholds: color error above 0.28, or above 0.10 with neighbour noise above 0.20.</summary>
    internal static bool IsDamaged(IntegrityMetrics metrics)
        => metrics.ColorError > .28 || metrics.ColorError > .10 && metrics.NeighborNoise > .20;

    /// <exception cref="UpscaleException"><see cref="UpscaleFailure.DamagedOutput"/>.</exception>
    internal static IntegrityMetrics Validate(MagickImage reference, MagickImage output)
    {
        var metrics = Measure(reference, output);
        if (IsDamaged(metrics))
            throw new UpscaleException(UpscaleFailure.DamagedOutput,
                $"The AI output looks damaged (color error {metrics.ColorError:F3}, neighbour noise {metrics.NeighborNoise:F3}).");
        return metrics;
    }
}
