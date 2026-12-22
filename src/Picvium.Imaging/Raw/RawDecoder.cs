using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Raw;

/// <summary>
/// Camera RAW through LibRaw (the engine's DNG coder, T1-FMT-C2b, D-061). The viewer shows the full RAW developed to
/// RGB16 (camera white balance, sRGB, orientation applied once here); thumbnails use the embedded JPEG preview when the
/// file has one. Source precision comes from the RAW directories (C2a) and stays unknown where they cannot be read;
/// the RGB16 working depth is never reported as the source's. EXIF comes from the preview LibRaw extracts (camera EXIF
/// or LibRaw's own summary of the RAW tags); without it only make and model are shown.
/// </summary>
internal static class RawDecoder
{
    /// <summary>LibRaw's raw buffer limit in MiB (checked by LibRaw after unpacking, so not a hard unpack limit).</summary>
    private const int MaxRawMemoryMiB = 512;

    private static MagickReadSettings Settings(bool preview)
    {
        var settings = new MagickReadSettings { Format = MagickFormat.Dng };
        settings.SetDefine(MagickFormat.Dng, "max-raw-memory", MaxRawMemoryMiB.ToString(System.Globalization.CultureInfo.InvariantCulture));
        settings.SetDefine(MagickFormat.Dng, "use-camera-wb", "true");
        if (preview) settings.SetDefine(MagickFormat.Dng, "read-thumbnail", "true");
        return settings;
    }

    internal static DecodedImage Decode(FileStream stream, ImageDecodeLimits limits, int? previewSide, CancellationToken token)
    {
        if (stream.Length > RawTiffMetadata.MaxFileBytes)
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The RAW file exceeds its file-size limit.");
        // Classic TIFF RAW: stored sample bits and the EXIF capture time from the source directories. The preflight is
        // advisory: LibRaw reads files it cannot parse, except that its own limits stay fatal.
        RawTiffInformation? directories = null;
        try { directories = RawTiffMetadata.Read(stream, limits, token); }
        catch (ImageDecodeException ex) when (ex.Failure == ImageDecodeFailure.Corrupt) { }
        token.ThrowIfCancellationRequested();

        using var ping = new MagickImage();
        stream.Position = 0;
        ping.Ping(stream, Settings(preview: true));
        var size = new ImagePixelSize((int)Math.Min(ping.Width, int.MaxValue), (int)Math.Min(ping.Height, int.MaxValue));
        ImageDecoder.CheckLimits(size, limits);
        if (ping.Page is { Width: > 0, Height: > 0 } sensor)
            ImageDecoder.CheckLimits(new ImagePixelSize((int)Math.Min(sensor.Width, int.MaxValue), (int)Math.Min(sensor.Height, int.MaxValue)), limits);
        token.ThrowIfCancellationRequested();

        var previewBytes = ping.GetAttribute("dng:thumbnail.type") == "jpeg" ? ping.GetProfile("dng:thumbnail")?.ToByteArray() : null;
        var source = SourceInfo(ping, previewBytes, directories, size);
        var flip = ping.Orientation;

        var previewImage = previewSide is { } side
            ? previewBytes is not null ? TryPreview(previewBytes, side, flip, size, token) : TryBitmapPreview(ping, side, flip, size, limits, token)
            : null;
        if (previewImage is not null)
        {
            try
            {
                var orientation = ImageDecoder.Orient(previewImage);
                source = source with { ColorHandling = ImageColorManagement.Normalize(previewImage, token), IsPreview = true };
                return new DecodedImage(previewImage, ImageFileFormat.CameraRaw, 0, 1, source) { SourceOrientation = orientation };
            }
            catch { previewImage.Dispose(); throw; }
        }

        var image = new MagickImage();
        try
        {
            // DNG 1.7 JPEG XL raw data is expanded in memory first (C3d); the source information above stays the original's.
            using var expanded = DngJxl.Needed(directories) ? DngJxl.Transcode(stream, directories!, limits, token) : null;
            var raw = (Stream?)expanded ?? stream;
            raw.Position = 0;
            image.Read(raw, Settings(preview: false));
            token.ThrowIfCancellationRequested();
            var orientation = ImageDecoder.Orient(image);
            source = source with { ColorHandling = ImageColorManagement.Normalize(image, token) };
            var decoded = new DecodedImage(image, ImageFileFormat.CameraRaw, 0, 1, source) { SourceOrientation = orientation };
            image = null;
            return decoded;
        }
        finally { image?.Dispose(); }
    }

    // The embedded JPEG, decoded at a reduced DCT scale. Its own EXIF orientation wins; a preview without one takes
    // the RAW's flip, so the thumbnail is upright like the full image.
    private static MagickImage? TryPreview(byte[] jpeg, int side, Orientation flip, ImagePixelSize rawSize, CancellationToken token)
    {
        var image = new MagickImage();
        try
        {
            var settings = new MagickReadSettings { Format = MagickFormat.Jpeg };
            image.Ping(jpeg, settings);
            ImageDecoder.CheckLimits(new((int)image.Width, (int)image.Height), ImageDecodeLimits.Default);
            if (image.Width > (uint)side || image.Height > (uint)side) settings.SetDefine(MagickFormat.Jpeg, "size", $"{side}x{side}");
            image.Read(jpeg, settings);
            token.ThrowIfCancellationRequested();
            if (!PreviewOrientationSafe(image, flip, rawSize)) return null;
            var result = image;
            image = null;
            return result;
        }
        catch (MagickException) { return null; } // a damaged preview falls back to the full RAW
        finally { image?.Dispose(); }
    }

    private static MagickImage? TryBitmapPreview(MagickImage ping, int side, Orientation flip, ImagePixelSize rawSize, ImageDecodeLimits limits, CancellationToken token)
    {
        if (ping.GetAttribute("dng:thumbnail.type") != "bitmap") return null;
        var dimensions = ping.GetAttribute("dng:thumbnail.geometry")?.Split('x');
        if (dimensions is not { Length: 2 } || !int.TryParse(dimensions[0], out var width) || !int.TryParse(dimensions[1], out var height)
            || width <= 0 || height <= 0 || width > limits.MaxDimension || height > limits.MaxDimension
            || (long)width * height > Math.Min(limits.MaxPixels, 8L << 20)) return null;
        var bits = ping.GetAttribute("dng:thumbnail.bits"); var colors = ping.GetAttribute("dng:thumbnail.colors");
        if (bits != "8" || colors != "3") return null; // Only this measured LibRaw bitmap layout is enabled.
        var bytes = ping.GetProfile("dng:thumbnail")?.ToByteArray();
        if (bytes is null || bytes.LongLength != (long)width * height * 3) return null;
        token.ThrowIfCancellationRequested();
        var image = new MagickImage(bytes, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGB));
        try
        {
            if (!PreviewOrientationSafe(image, flip, rawSize)) return null;
            if (image.Width > side || image.Height > side) image.Thumbnail(new MagickGeometry((uint)side, (uint)side) { Greater = true });
            token.ThrowIfCancellationRequested();
            var result = image; image = null; return result;
        }
        finally { image?.Dispose(); }
    }

    private static bool PreviewOrientationSafe(MagickImage image, Orientation flip, ImagePixelSize rawSize)
    {
            if (image.Orientation is Orientation.Undefined or Orientation.TopLeft && flip is not (Orientation.Undefined or Orientation.TopLeft)) image.Orientation = flip;
            // The preview may already be rotated independently of the RAW (Leaf MOS in the C1 corpus).
            // LibRaw's generated JPEG EXIF can carry the main-image flip, so an EXIF tag alone cannot prove it.
            // If that flip would disagree with the upright RAW's aspect, use full RAW pixels instead of guessing.
            var rawTurned = flip is Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom;
            var previewTurned = image.Orientation is Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom;
            var rawWidth = rawTurned ? rawSize.Height : rawSize.Width;
            var rawHeight = rawTurned ? rawSize.Width : rawSize.Height;
            var previewWidth = previewTurned ? image.Height : image.Width;
            var previewHeight = previewTurned ? image.Width : image.Height;
            if (Math.Abs(rawWidth - rawHeight) > 1 && Math.Abs((long)previewWidth - previewHeight) > 1
                && (rawWidth > rawHeight) != (previewWidth > previewHeight)) return false;
            return true;
    }

    private static ImageSourceInfo SourceInfo(MagickImage ping, byte[]? preview, RawTiffInformation? directories, ImagePixelSize size)
    {
        ImageMetadata? exif = null;
        DateTime? captured = directories?.CapturedAt;
        if (preview is not null)
        {
            try
            {
                using var jpeg = new MagickImage();
                jpeg.Ping(preview, new MagickReadSettings { Format = MagickFormat.Jpeg });
                exif = ImageMetadata.Read(jpeg);
                if (captured is null)
                {
                    var profile = jpeg.GetExifProfile();
                    // LibRaw's own preview EXIF stores the shot time as DateTime (no offset): an unspecified local time.
                    captured = ImageMetadata.ReadDate(profile?.GetValue(ExifTag.DateTimeOriginal)?.Value
                        ?? profile?.GetValue(ExifTag.DateTime)?.Value, null).Date;
                }
            }
            catch (Exception ex) when (ex is MagickException or ArgumentException or InvalidOperationException) { }
        }
        var make = ImageMetadata.Clean(ping.GetAttribute("dng:make"));
        var model = ImageMetadata.Clean(ping.GetAttribute("dng:camera.model.name"));
        var flip = (int)ping.Orientation is >= 1 and <= 8 ? (int)ping.Orientation : (int?)null;
        var metadata = (exif ?? new ImageMetadata()) with
        {
            Make = exif?.Make ?? make, Model = exif?.Model ?? model, Orientation = flip,
            NativeColorSpace = "RAW", SourceWidth = size.Width, SourceHeight = size.Height,
        };
        var bits = directories?.Planes.Count > 0 ? (int?)directories.Planes.Max(p => p.StoredSampleBits.Count > 0 ? (int)p.StoredSampleBits.Max() : 0) : null;
        if (bits is 0) bits = null;
        return new ImageSourceInfo((uint)(bits ?? 0), null, captured, null, metadata) { IsRaw = true, RawSampleBits = bits };
    }
}
