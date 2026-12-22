using System.Buffers.Binary;
using ImageMagick;

namespace Picvium.Imaging.Vector;

/// <summary>Adobe EPSF 3.0 section 5.2, DOS binary header. Never passes PostScript bytes to a renderer.</summary>
internal static class EpsPreviewDecoder
{
    internal const long MaxFileBytes = 256L << 20;
    internal const int MaxPreviewBytes = 32 << 20;

    internal static DecodedImage Decode(Stream stream, ImageDecodeLimits limits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (stream.Length > MaxFileBytes) throw TooLarge();
        if (stream.Length < 30) throw Corrupt();
        Span<byte> header = stackalloc byte[30];
        stream.Position = 0;
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual(new byte[] { 0xc5, 0xd0, 0xd3, 0xc6 })) throw Corrupt();
        var ps = Section(header, 4, stream.Length);
        var wmf = Section(header, 12, stream.Length);
        var tiff = Section(header, 20, stream.Length);
        if (ps.Length == 0 || (wmf.Length != 0 && tiff.Length != 0)) throw Corrupt();
        var preview = tiff.Length != 0 ? tiff : wmf;
        if (preview.Length == 0)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "The EPS has no supported embedded preview.");
        if (preview.Offset < ps.Offset + ps.Length && ps.Offset < preview.Offset + preview.Length) throw Corrupt();
        if (preview.Length > MaxPreviewBytes) throw TooLarge();
        // The header checksum is advisory, not a trust boundary. All ranges and decoded dimensions are checked.
        stream.Position = ps.Offset;
        Span<byte> signature = stackalloc byte[4];
        if (ps.Length < 4) throw Corrupt();
        stream.ReadExactly(signature);
        if (!signature.SequenceEqual("%!PS"u8)) throw Corrupt();
        stream.Position = preview.Offset;
        var bytes = new byte[(int)preview.Length];
        for (var offset = 0; offset < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(81920, bytes.Length - offset);
            stream.ReadExactly(bytes.AsSpan(offset, count));
            offset += count;
        }
        var format = ImageFormats.Detect(bytes.AsSpan(0, Math.Min(ImageFormats.HeaderLength, bytes.Length)));
        if (format != (tiff.Length != 0 ? ImageFileFormat.Tiff : ImageFileFormat.Wmf)) throw Corrupt();
        var info = ImageFormats.Get(format.Value);
        if (!info.IsAvailable)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "The EPS preview renderer is unavailable.");
        if (format == ImageFileFormat.Wmf)
        {
            using var memory = new MemoryStream(bytes, writable: false);
            MetafileSource.Validate(memory, format.Value, token);
        }
        var settings = new MagickReadSettings { Format = info.Coder, FrameIndex = 0, FrameCount = 1 };
        if (format == ImageFileFormat.Wmf) settings.Density = new Density(96);
        var image = new MagickImage();
        try
        {
            image.Ping(bytes, settings);
            ImageDecoder.CheckLimits(new((int)image.Width, (int)image.Height), limits);
            if (format == ImageFileFormat.Wmf && (image.Width > SvgSource.MaxRasterDimension || image.Height > SvgSource.MaxRasterDimension)) throw TooLarge();
            token.ThrowIfCancellationRequested();
            image.Read(bytes, settings);
            ImageDecoder.CheckLimits(new((int)image.Width, (int)image.Height), limits);
            var orientation = ImageDecoder.Orient(image);
            ImageDecoder.CheckLimits(new((int)image.Width, (int)image.Height), limits);
            if (image.ColorSpace != ColorSpace.sRGB) image.ColorSpace = ColorSpace.sRGB;
            token.ThrowIfCancellationRequested();
            // Preview EXIF/camera time/bits do not describe the source EPS, so do not present them as source metadata.
            return new DecodedImage(image, ImageFileFormat.EpsPreview, 0, 1, new ImageSourceInfo(0, null, null) { IsPreview = true })
            { SourceOrientation = orientation };
        }
        catch { image.Dispose(); throw; }
    }

    private static (long Offset, long Length) Section(ReadOnlySpan<byte> header, int index, long fileLength)
    {
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(header[index..]);
        long length = BinaryPrimitives.ReadUInt32LittleEndian(header[(index + 4)..]);
        if (offset == 0 && length == 0) return (0, 0);
        if (offset < 30 || length == 0 || offset + length > fileLength) throw Corrupt();
        return (offset, length);
    }
    private static ImageDecodeException Corrupt() => new(ImageDecodeFailure.Corrupt, "The EPS preview header or content is invalid.");
    private static ImageDecodeException TooLarge() => new(ImageDecodeFailure.TooLarge, "The EPS preview exceeds its limits.");
}
