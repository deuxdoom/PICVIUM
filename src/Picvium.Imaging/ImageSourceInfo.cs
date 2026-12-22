using System.Buffers.Binary;
using ImageMagick;

namespace Picvium.Imaging;

/// <summary>The rendition delivered to the SDR viewer, editor and encoder. No HDR monitor output is implied.</summary>
public enum SourceHdrHandling { None, PqToSdr, HlgToSdr, UltraHdrSdrBase, Unverified }

/// <summary>Source precision and EXIF date, captured before display colour conversion.</summary>
public sealed record ImageSourceInfo(uint ChannelDepth, int? BitsPerPixel, DateTime? CapturedAt,
    TimeSpan? CapturedOffset = null, ImageMetadata? Metadata = null)
{
    public SourceColorHandling ColorHandling { get; init; }
    public SourceHdrHandling HdrHandling { get; init; }
    /// <summary>Camera RAW developed by LibRaw (T1-FMT-C2b); <see cref="ChannelDepth"/> is then the stored sample bits or 0.</summary>
    public bool IsRaw { get; init; }

    /// <summary>Only an embedded preview was decoded; its precision is not the original document's precision.</summary>
    public bool IsPreview { get; init; }

    /// <summary>Bits per stored RAW sample read from the file's own directories, or null when the format hides them.</summary>
    public int? RawSampleBits { get; init; }

    internal static ImageSourceInfo Read(MagickImage image, ImageFileFormat format, ReadOnlySpan<byte> header)
    {
        var depth = image.Depth;
        int? bits = image.ColorType switch
        {
            ColorType.Bilevel => 1,
            ColorType.Grayscale => (int)image.Depth,
            ColorType.GrayscaleAlpha => (int)image.Depth * 2,
            ColorType.TrueColor => (int)image.Depth * 3,
            ColorType.TrueColorAlpha => (int)image.Depth * 4,
            ColorType.ColorSeparation => (int)image.Depth * 4,
            ColorType.ColorSeparationAlpha => (int)image.Depth * 5,
            _ => null,
        };
        // PNG stores source depth/type explicitly, including indexed and sub-byte grayscale images.
        if (format == ImageFileFormat.Png && header.Length >= 26)
        {
            depth = header[24];
            var channels = header[25] switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
            bits = channels > 0 ? header[24] * channels : null;
        }
        if (format == ImageFileFormat.Bmp)
        {
            var offset = header.StartsWith("BM"u8) ? 14 : 0;
            if (header.Length >= offset + 16)
            {
                var dibSize = BinaryPrimitives.ReadUInt32LittleEndian(header[offset..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(header[(offset + (dibSize == 12 ? 10 : 14))..]);
            }
        }
        // The registry accepts only WBMP type 0: one monochrome bit per pixel, regardless of engine palette type.
        if (format == ImageFileFormat.Wbmp)
        {
            depth = 1;
            bits = 1;
        }
        // PSD/PSB store the merged image's channel count and depth in the header. The engine reports alpha for the
        // composite as soon as a layer is transparent, although the file's merged image has none (SAMPLE_02.psd).
        if (format == ImageFileFormat.Psd && header.Length >= 26 && header.StartsWith("8BPS"u8))
        {
            var channels = BinaryPrimitives.ReadUInt16BigEndian(header[12..]);
            var channelDepth = BinaryPrimitives.ReadUInt16BigEndian(header[22..]);
            if (channels is >= 1 and <= 56 && channelDepth is 1 or 8 or 16 or 32)
            {
                depth = channelDepth;
                bits = channels * channelDepth;
            }
        }
        DateTime? captured = null;
        TimeSpan? capturedOffset = null;
        try
        {
            var profile = image.GetExifProfile();
            (captured, capturedOffset) = ImageMetadata.ReadDate(profile?.GetValue(ExifTag.DateTimeOriginal)?.Value,
                profile?.GetValue(ExifTag.OffsetTimeOriginal)?.Value?.Trim());
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException or InvalidOperationException)
        {
            // A bad optional tag must not prevent displaying otherwise valid pixels.
        }
        return new ImageSourceInfo(depth, bits, captured, capturedOffset, ImageMetadata.Read(image));
    }
}
