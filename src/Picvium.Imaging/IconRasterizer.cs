using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Vector;

namespace Picvium.Imaging;

/// <summary>File kinds a toolbar icon theme may contain (T-ICON-01).</summary>
public enum IconFileKind
{
    Svg,
    Png,
}

/// <summary>
/// Renders one toolbar icon from a third-party theme (untrusted SVG or PNG) to at most <c>pixelSize</c> on its longer
/// side. SVG passes the same validation as viewed SVG files (no scripts, external references or entity declarations) and is drawn at
/// the density of the target size, so it stays sharp at any display scale; PNG is checked by signature and size.
/// </summary>
public static class IconRasterizer
{
    public const int MaxBytes = 512 * 1024;
    public const int MaxPixelSize = 256;
    private static readonly ImageDecodeLimits Limits = new(1024, 1024 * 1024);

    public static DecodedImage Render(byte[] data, IconFileKind kind, int pixelSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelSize, 8);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pixelSize, MaxPixelSize);
        if (data.Length > MaxBytes) throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The icon file is too large.");
        cancellationToken.ThrowIfCancellationRequested();
        ImagingEngine.EnsureInitialized();
        MagickImage? image = null;
        try
        {
            if (kind == IconFileKind.Svg)
            {
                using var stream = new MemoryStream(data, writable: false);
                var (bytes, size) = SvgSource.Read(stream, compressed: false, Limits, cancellationToken);
                var density = 96.0 * pixelSize / Math.Max(1, Math.Max(size.Width, size.Height));
                image = new MagickImage(bytes, new MagickReadSettings
                {
                    Format = MagickFormat.Rsvg, Density = new Density(density), BackgroundColor = MagickColors.Transparent,
                });
            }
            else
            {
                if (ImageFormats.Detect(data, ".png") != ImageFileFormat.Png)
                    throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "The icon is not a PNG file.");
                var settings = new MagickReadSettings { Format = MagickFormat.Png };
                image = new MagickImage();
                image.Ping(data, settings);
                ImageDecoder.CheckLimits(new ImagePixelSize((int)image.Width, (int)image.Height), Limits);
                image.Read(data, settings);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (image.Width > (uint)pixelSize || image.Height > (uint)pixelSize)
                image.Resize(new MagickGeometry((uint)pixelSize, (uint)pixelSize)); // keeps the aspect ratio
            if (image.ColorSpace != ColorSpace.sRGB) image.ColorSpace = ColorSpace.sRGB;
            var icon = new DecodedImage(image, kind == IconFileKind.Svg ? ImageFileFormat.Svg : ImageFileFormat.Png, 0, 1,
                new ImageSourceInfo(0, null, null));
            image = null;
            return icon;
        }
        catch (MagickException ex) { throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The icon could not be drawn.", ex); }
        finally { image?.Dispose(); }
    }
}
