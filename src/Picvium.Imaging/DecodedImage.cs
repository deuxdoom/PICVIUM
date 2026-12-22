using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

/// <summary>Decoded pixels held by the engine until they are copied to a display surface.</summary>
public sealed class DecodedImage : IDisposable
{
    private MagickImage? _image;

    internal DecodedImage(MagickImage image, ImageFileFormat format, int page, int pageCount, ImageSourceInfo sourceInfo)
    {
        _image = image;
        Format = format;
        Page = page;
        PageCount = pageCount;
        Size = new ImagePixelSize((int)image.Width, (int)image.Height);
        HasAlpha = image.HasAlpha;
        SourceInfo = sourceInfo;
    }

    public ImageFileFormat Format { get; }

    public ImagePixelSize Size { get; }

    public bool HasAlpha { get; }
    public ImageSourceInfo SourceInfo { get; }

    /// <summary>Logical PDF geometry, independent of the preview or region raster's pixel size.</summary>
    public PdfPageSize? PdfPageSize { get; internal init; }

    /// <summary>
    /// The EXIF/TIFF orientation the file asked for (1-8, 1 = none). It is already applied to the pixels and
    /// <see cref="Size"/>; a writer must not apply it again (D-040).
    /// </summary>
    public int SourceOrientation { get; internal init; } = 1;

    /// <summary>Zero-based page (or icon entry) shown; 0 for formats without pages.</summary>
    public int Page { get; }

    /// <summary>Pages or icon entries in the file; 1 for formats without pages.</summary>
    public int PageCount { get; }

    /// <summary>
    /// Writes 8-bit BGRA rows with straight (unpremultiplied) alpha to <paramref name="destination"/>,
    /// e.g. a locked bitmap. Opaque images get alpha 255. Bytes past <c>Width * 4</c> in each row are untouched.
    /// </summary>
    public void CopyBgraTo(nint destination, int rowBytes, CancellationToken cancellationToken)
    {
        var image = _image ?? throw new ObjectDisposedException(nameof(DecodedImage));
        ArgumentOutOfRangeException.ThrowIfZero(destination);
        PixelExport.CopyBgra(image, destination, rowBytes, cancellationToken);
    }

    /// <summary>Display-only transform on an owned decode, after any canonical sRGB cache capture.</summary>
    public void ApplyDisplayProfile(byte[]? profile, CancellationToken token)
    {
        if (profile is not null) ImageColorManagement.ApplyDisplayProfile(_image ?? throw new ObjectDisposedException(nameof(DecodedImage)), profile, token);
    }

    /// <summary>Hands the engine image (full precision, orientation applied) to the caller, e.g. the encoder.</summary>
    internal MagickImage Detach()
    {
        var image = _image ?? throw new ObjectDisposedException(nameof(DecodedImage));
        _image = null;
        return image;
    }

    public void Dispose()
    {
        _image?.Dispose();
        _image = null;
    }
}
