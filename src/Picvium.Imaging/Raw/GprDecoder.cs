using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;

namespace Picvium.Imaging.Raw;

/// <summary>
/// GoPro GPR (DNG with VC-5 compressed CFA, T1-FMT-C3c, D-064). The isolated GPR SDK worker converts a copy of the file
/// to an uncompressed DNG, and LibRaw develops that DNG to RGB16 (camera WB, sRGB). Everything shown about the source
/// (camera fields, orientation, capture time) comes from the original GPR, never from the converted DNG. GPR files carry
/// no embedded preview, so thumbnails are reduced from the full image.
/// </summary>
internal static class GprDecoder
{
    private const uint Vc5Compression = 9;

    internal static bool IsAvailable => RawNative.IsAvailable && GprWorker.IsAvailable;

    internal static DecodedImage Decode(FileStream stream, ImageDecodeLimits limits, CancellationToken token)
    {
        if (!IsAvailable)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "The GPR decoder is unavailable on this platform.");
        if (stream.Length > RawTiffMetadata.MaxFileBytes)
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The RAW file exceeds its file-size limit.");
        var directories = RawTiffMetadata.Read(stream, limits, token);
        var planes = directories is { IsDng: true } ? directories.Planes.Where(p => p.Compression == Vc5Compression).ToArray() : [];
        if (planes.Length != 1)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "The file is not a VC-5 compressed GoPro GPR.");
        var sensor = planes[0].Size;

        var gpr = LibRawSession.ReadPinned(stream, token);
        RawNative.Information original;
        ImageSourceInfo source;
        Orientation orientation;
        using (var raw = LibRawSession.Open(gpr, "GPR", limits, token))
        {
            original = raw.Info;
            orientation = raw.Orientation;
            // VC-5 declares 16-bit samples with a 14-bit white level, so the stored precision stays unknown; RGB16 is
            // only the working depth. The capture time is the GPR's own EXIF DateTimeOriginal (no timezone is guessed).
            source = new ImageSourceInfo(0, null, directories!.CapturedAt, null, raw.Metadata()) { IsRaw = true };
        }

        // The SDK peaked at about 9 bytes per sensor pixel on the GoPro corpus (HERO9 23 MP: 212 MB).
        var pixels = (long)sensor.Width * sensor.Height;
        var memory = Math.Min(4L << 30, (256L << 20) + gpr.LongLength + pixels * 16);
        var converted = GprWorker.Convert(gpr, pixels * 2 + (32L << 20), memory, token);
        if (converted.Width != sensor.Width || converted.Height != sensor.Height)
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The GPR conversion changed the sensor size.");
        using var dng = LibRawSession.Open(converted.Dng, "GPR", limits, token);
        if (dng.Info.Width != original.Width || dng.Info.Height != original.Height || dng.Info.RawWidth != original.RawWidth
            || dng.Info.RawHeight != original.RawHeight || dng.Info.Flip != original.Flip)
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The converted GPR does not match its source.");
        return LibRawSession.Finish(dng.Develop(limits), source, orientation, ImageFileFormat.GoProGpr);
    }
}
