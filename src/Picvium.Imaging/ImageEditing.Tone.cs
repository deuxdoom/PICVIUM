using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging;

public static partial class ImageEditing
{
    internal static void Levels(MagickImage image, LevelsSettings settings, CancellationToken token)
    {
        settings.Validate(); if (settings.IsNeutral) return;
        var lookup = new double[65536];
        for (var i = 0; i < lookup.Length; i++) lookup[i] = settings.Apply(i / 65535.0);
        TransformRgb(image, null, (r, g, b, _, _, _) => (lookup[Quantum(r)], lookup[Quantum(g)], lookup[Quantum(b)]), token);
    }

    internal static void Vibrance(MagickImage image, VibranceSettings settings, CancellationToken token)
    {
        settings.Validate(); if (settings.Amount == 0) return;
        TransformRgb(image, null, (r, g, b, _, _, _) => settings.Apply(r, g, b), token);
    }

    internal static void ToneCurve(MagickImage image, CurveSettings settings, CancellationToken token)
    {
        settings.Validate(); if (settings.IsNeutral) return;
        var lookup = new double[65536];
        for (var i = 0; i < lookup.Length; i++) lookup[i] = settings.Apply(i / 65535.0);
        TransformRgb(image, null, (r, g, b, _, _, _) => (lookup[Quantum(r)], lookup[Quantum(g)], lookup[Quantum(b)]), token);
    }

    internal static void GaussianBlur(MagickImage image, BlurSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.Radius == 0) return;
        void Progress(object? sender, ProgressEventArgs e) => e.Cancel = token.IsCancellationRequested;
        image.Progress += Progress;
        try
        {
            // Native two-pass Gaussian convolution, including visibility-weighted RGB and blurred alpha.
            // https://usage.imagemagick.org/blur/#blur_gaussian
            image.Blur(0, settings.Radius, Channels.RGBA);
            token.ThrowIfCancellationRequested();
        }
        catch (MagickException) when (token.IsCancellationRequested) { token.ThrowIfCancellationRequested(); throw; }
        finally
        {
            // A cancelled native blur may dispose/replace its image handle. Do not mask cancellation
            // with ObjectDisposedException when Magick.NET unregisters the native progress callback.
            try { image.Progress -= Progress; }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        }
    }
}
