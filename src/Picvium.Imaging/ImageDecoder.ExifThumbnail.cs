using ImageMagick;

namespace Picvium.Imaging;

public static partial class ImageDecoder
{
    private static DecodedImage? TryExifThumbnail(string path, int side, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); ImagingEngine.EnsureInitialized();
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".jpe" or ".tif" or ".tiff")) return null;
        MagickImage? thumbnail = null;
        try
        {
            using var stream = File.OpenRead(path); var header = new byte[ImageFormats.HeaderLength]; var count = stream.ReadAtLeast(header, header.Length, false);
            var format = ImageFormats.Detect(header.AsSpan(0, count), extension, stream.Length);
            if (format is not (ImageFileFormat.Jpeg or ImageFileFormat.Tiff)) return null;
            using var ping = new MagickImage(); stream.Position = 0;
            ping.Ping(stream, new MagickReadSettings { Format = ImageFormats.Get(format.Value).Coder, FrameIndex = 0, FrameCount = 1 });
            token.ThrowIfCancellationRequested();
            if (ping.GetExifProfile() is not { } exif || ExifThumbnailBytes.Read(exif.ToByteArray()) is not { } embedded) return null;
            // An embedded preview has separate colour metadata and can predate the author's SDR rendition.
            if (format == ImageFileFormat.Jpeg && UltraHdrJpeg.HasSignal(stream, header.AsSpan(0, count), token)) return null;
            thumbnail = new MagickImage(); thumbnail.Ping(embedded.Jpeg, new MagickReadSettings { Format = MagickFormat.Jpeg });
            if (thumbnail.Width == 0 || thumbnail.Height == 0 || thumbnail.Width > 4096 || thumbnail.Height > 4096
                || Math.Max(thumbnail.Width, thumbnail.Height) < Math.Min(side, Math.Max(ping.Width, ping.Height))) return null;
            thumbnail.Read(embedded.Jpeg, new MagickReadSettings { Format = MagickFormat.Jpeg }); token.ThrowIfCancellationRequested();
            // Untagged thumbnails of wide-gamut files cannot safely inherit the main image's color profile.
            if (thumbnail.GetColorProfile() is null && (ping.ColorSpace != ColorSpace.sRGB
                || ping.GetColorProfile() is { } profile && !profile.ToByteArray().AsSpan().SequenceEqual(ColorProfiles.SRGB.ToByteArray()))) return null;
            var source = ImageSourceInfo.Read(ping, format.Value, header.AsSpan(0, count));
            var mainFlip = ping.Orientation;
            var ownOrientation = thumbnail.GetExifProfile()?.GetValue(ExifTag.Orientation)?.Value ?? 0;
            if (ownOrientation is >= 1 and <= 8) thumbnail.Orientation = (Orientation)ownOrientation;
            else if (embedded.Orientation > 0) thumbnail.Orientation = (Orientation)embedded.Orientation;
            else if (mainFlip is Orientation.Undefined or Orientation.TopLeft) thumbnail.Orientation = Orientation.TopLeft;
            else return null;
            static bool Turned(Orientation value) => value is Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom;
            var width = Turned(mainFlip) ? ping.Height : ping.Width; var height = Turned(mainFlip) ? ping.Width : ping.Height;
            var previewWidth = Turned(thumbnail.Orientation) ? thumbnail.Height : thumbnail.Width;
            var previewHeight = Turned(thumbnail.Orientation) ? thumbnail.Width : thumbnail.Height;
            if (Math.Abs(width - (double)height) > 1 && (width > height) != (previewWidth > previewHeight)) return null;
            var orientation = Orient(thumbnail);
            source = source with { ColorHandling = ImageColorManagement.Normalize(thumbnail, token) };
            var decoded = new DecodedImage(thumbnail, format.Value, 0, 1, source) { SourceOrientation = orientation }; thumbnail = null; return decoded;
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException or NotSupportedException) { token.ThrowIfCancellationRequested(); return null; }
        finally { thumbnail?.Dispose(); }
    }
}
