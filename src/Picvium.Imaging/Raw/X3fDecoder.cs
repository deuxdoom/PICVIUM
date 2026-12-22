using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;

namespace Picvium.Imaging.Raw;

/// <summary>Full X3F pixels from LibRaw with X3FTOOLS enabled; embedded previews are used only for thumbnails.</summary>
internal static class X3fDecoder
{
    internal static DecodedImage Decode(FileStream stream, ImageDecodeLimits limits, int? previewSide, CancellationToken token)
    {
        if (!RawNative.IsAvailable)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "The X3F decoder is unavailable on this platform.");
        X3fSource.Validate(stream, limits, token);
        using var raw = LibRawSession.Open(LibRawSession.ReadPinned(stream, token), "X3F", limits, token);
        var orientation = raw.Orientation;
        // Compressed Foveon samples do not establish source precision. Working RGB16 is separate.
        // Native timestamp is not enough to prove the source timezone/calendar, so capture date stays unknown.
        var source = new ImageSourceInfo(0, null, null, null, raw.Metadata()) { IsRaw = true };
        if (previewSide is not null && raw.JpegThumbnail() is { } jpeg
            && Preview(jpeg, orientation, raw.Info, previewSide.Value, limits, token) is { } preview)
            return LibRawSession.Finish(preview, source with { IsPreview = true }, orientation, ImageFileFormat.SigmaX3f);
        return LibRawSession.Finish(raw.Develop(limits), source, orientation, ImageFileFormat.SigmaX3f);
    }

    private static MagickImage? Preview(byte[] jpeg, Orientation orientation, RawNative.Information raw, int hint,
        ImageDecodeLimits limits, CancellationToken token)
    {
        var image = new MagickImage();
        try
        {
            var settings = new MagickReadSettings { Format = MagickFormat.Jpeg };
            image.Ping(jpeg, settings);
            ImageDecoder.CheckLimits(new((int)image.Width, (int)image.Height), limits);
            if (image.Width > (uint)hint || image.Height > (uint)hint)
                settings.SetDefine(MagickFormat.Jpeg, "size", $"{hint}x{hint}");
            image.Read(jpeg, settings);
            token.ThrowIfCancellationRequested();
            var flip = image.Orientation is Orientation.Undefined or Orientation.TopLeft ? orientation : image.Orientation;
            var turned = flip is Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom;
            var rawTurned = orientation is Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom;
            var wide = turned ? image.Height >= image.Width : image.Width >= image.Height;
            if (raw.Width != raw.Height && wide != (rawTurned ? raw.Height >= raw.Width : raw.Width >= raw.Height)) return null;
            image.Orientation = flip;
            var result = image; image = null; return result;
        }
        catch (MagickException) { return null; }
        finally { image?.Dispose(); }
    }
}
