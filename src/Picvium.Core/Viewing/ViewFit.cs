using Picvium.Core.Imaging;

namespace Picvium.Core.Viewing;

/// <summary>
/// Fit-to-viewport math. Zoom 1.0 means one image pixel per device pixel (true 100%),
/// so the same image looks equally sharp at any display scaling.
/// </summary>
public static class ViewFit
{
    /// <summary>
    /// Largest zoom that shows the whole image inside the viewport. Without <paramref name="allowUpscale"/>
    /// small images stay at 100% (MASTER_SPEC: no excessive enlargement by default).
    /// Returns 0 when there is nothing to show.
    /// </summary>
    public static double FitZoom(ImagePixelSize image, DipSize viewport, double renderScaling, bool allowUpscale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(renderScaling);
        if (image.IsEmpty || viewport.IsEmpty)
            return 0;
        var zoom = Math.Min(viewport.Width * renderScaling / image.Width, viewport.Height * renderScaling / image.Height);
        return allowUpscale ? zoom : Math.Min(zoom, 1.0);
    }

    /// <summary>On-screen size of the image at <paramref name="zoom"/>, in DIP.</summary>
    public static DipSize DisplaySize(ImagePixelSize image, double zoom, double renderScaling)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(renderScaling);
        return new DipSize(image.Width * zoom / renderScaling, image.Height * zoom / renderScaling);
    }
}
