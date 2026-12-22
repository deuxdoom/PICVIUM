using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

public static partial class ImageEditing
{
    internal static void Vignette(MagickImage image, VignetteSettings settings, CancellationToken token)
    {
        settings.Validate(); if (settings.Amount == 0) return;
        var width = image.Width; var height = image.Height;
        TransformRgb(image, null, null, token, (r, g, b, x, y) => settings.Apply(r, g, b, (x + .5) / width, (y + .5) / height));
    }

    internal static void Straighten(MagickImage image, StraightenSettings settings, CancellationToken token)
    {
        settings.Validate(); token.ThrowIfCancellationRequested(); if (settings.Angle == 0) return;
        var output = settings.OutputSize(new((int)image.Width, (int)image.Height));
        if (output.Width > ImageDecodeLimits.Default.MaxDimension || output.Height > ImageDecodeLimits.Default.MaxDimension
            || output.PixelCount > ImageDecodeLimits.Default.MaxPixels) throw new ArgumentOutOfRangeException(nameof(settings), "The rotated output exceeds the image limit.");
        // Distort coordinates describe pixel edges; centers lie at n + .5.
        var sourceX = image.Width / 2.0; var sourceY = image.Height / 2.0;
        image.BackgroundColor = MagickColors.Transparent;
        image.VirtualPixelMethod = settings.AutoCrop ? VirtualPixelMethod.Edge : VirtualPixelMethod.Transparent;
        image.Alpha(AlphaAction.Set);
        image.FilterType = FilterType.Lanczos;
        void Progress(object? sender, ProgressEventArgs e) => e.Cancel = token.IsCancellationRequested;
        image.Progress += Progress;
        try
        {
            image.Distort(new DistortSettings(DistortMethod.ScaleRotateTranslate)
            { Viewport = new MagickGeometry((uint)output.Width, (uint)output.Height), Bestfit = false },
                [sourceX, sourceY, 1, settings.Angle, output.Width / 2.0, output.Height / 2.0]);
            token.ThrowIfCancellationRequested();
        }
        catch (MagickException) when (token.IsCancellationRequested) { token.ThrowIfCancellationRequested(); throw; }
        finally { image.Progress -= Progress; }
    }
}
