namespace Picvium.Core.Viewing;

/// <summary>An offset in DIP (for example the image centre relative to the viewport centre).</summary>
public readonly record struct DipVector(double X, double Y);

/// <summary>Zoom steps and pan math for the viewer (T1-03). Zoom 1.0 = one image pixel per device pixel.</summary>
public static class ViewZoom
{
    /// <summary>Steps for zoom in/out, like the preset lists of common viewers.</summary>
    public static IReadOnlyList<double> Steps { get; } =
        [0.05, 0.0625, 1 / 12.0, 0.1, 0.125, 1 / 6.0, 0.2, 0.25, 1 / 3.0, 0.5, 2 / 3.0, 0.75, 1, 1.25, 1.5, 2, 3, 4,
            6, 8, 12, 16, 24, 32];

    public static double Maximum => Steps[^1];

    private const double Tolerance = 1e-6;

    /// <summary>The next larger step, or <see cref="Maximum"/>.</summary>
    public static double In(double zoom)
        => Steps.FirstOrDefault(step => step > zoom * (1 + Tolerance), Maximum);

    /// <summary>
    /// The next smaller step. A fit zoom below the smallest step (huge images) stays the floor, so zooming out
    /// never goes below what fits the whole image.
    /// </summary>
    public static double Out(double zoom, double floor)
    {
        var step = Steps.LastOrDefault(step => step < zoom * (1 - Tolerance), 0);
        return Math.Max(step, Math.Min(floor, zoom));
    }

    /// <summary>
    /// Keeps the image inside the viewport: an axis that fits is centred (offset 0); an axis that overflows may move
    /// until an image edge reaches the viewport edge, never further.
    /// </summary>
    public static DipVector ClampPan(DipVector offset, DipSize display, DipSize viewport)
    {
        var limitX = Math.Max(0, (display.Width - viewport.Width) / 2);
        var limitY = Math.Max(0, (display.Height - viewport.Height) / 2);
        return new DipVector(Math.Clamp(offset.X, -limitX, limitX), Math.Clamp(offset.Y, -limitY, limitY));
    }

    /// <summary>
    /// The offset that keeps the image point under <paramref name="anchor"/> (relative to the viewport centre)
    /// in place when the display size changes from <paramref name="before"/> to <paramref name="after"/>.
    /// </summary>
    public static DipVector ZoomAt(DipVector offset, DipVector anchor, DipSize before, DipSize after)
    {
        if (before.IsEmpty)
            return default;
        return new DipVector(anchor.X - (anchor.X - offset.X) * after.Width / before.Width,
            anchor.Y - (anchor.Y - offset.Y) * after.Height / before.Height);
    }
}
