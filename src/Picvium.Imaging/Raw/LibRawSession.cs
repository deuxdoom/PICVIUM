using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;

namespace Picvium.Imaging.Raw;

/// <summary>
/// One LibRaw context of lib/Picvium.Raw.dll over an in-memory file (X3F, and GPR through its converted DNG). Progress
/// callbacks cancel native work; the context and native images are always released. Orientation is never applied here.
/// </summary>
internal sealed unsafe class LibRawSession : IDisposable
{
    private readonly byte[] _data; // pinned: LibRaw keeps reading the buffer after open
    private readonly string _name;
    private readonly CancellationToken _token;
    private readonly RawNative.Progress _progress;
    private nint _raw;

    private LibRawSession(byte[] data, string name, CancellationToken token)
    {
        (_data, _name, _token) = (data, name, token);
        _progress = (_, _, _, _) => token.IsCancellationRequested ? 1 : 0;
    }

    internal RawNative.Information Info;

    /// <summary>Reads the whole (already size-checked) stream into a pinned array, in cancellable chunks.</summary>
    internal static byte[] ReadPinned(Stream stream, CancellationToken token)
    {
        var data = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length), pinned: true);
        stream.Position = 0;
        for (var position = 0; position < data.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(64 * 1024, data.Length - position);
            stream.ReadExactly(data.AsSpan(position, count));
            position += count;
        }
        return data;
    }

    /// <summary>Opens <paramref name="pinned"/> (from <see cref="ReadPinned"/> or the GPR worker) and checks both sizes.</summary>
    internal static LibRawSession Open(byte[] pinned, string name, ImageDecodeLimits limits, CancellationToken token)
    {
        var session = new LibRawSession(pinned, name, token);
        try
        {
            session._raw = RawNative.Init(1); // no stderr data-error callback; all errors return to the app
            if (session._raw == 0) throw new OutOfMemoryException();
            RawNative.Configure(session._raw);
            RawNative.SetProgress(session._raw, session._progress, 0);
            session.Check(RawNative.Open(session._raw, (byte*)Marshal.UnsafeAddrOfPinnedArrayElement(pinned, 0), (nuint)pinned.Length));
            RawNative.Info(session._raw, out session.Info);
            ImageDecoder.CheckLimits(new(session.Info.Width, session.Info.Height), limits);
            ImageDecoder.CheckLimits(new(session.Info.RawWidth, session.Info.RawHeight), limits);
            return session;
        }
        catch { session.Dispose(); throw; }
    }

    /// <summary>The source flip LibRaw read (TIFF orientation through dcraw's flip bits), all eight cases.</summary>
    internal Orientation Orientation => Info.Flip switch
    {
        1 => Orientation.TopRight, 2 => Orientation.BottomLeft, 3 => Orientation.BottomRight, 4 => Orientation.LeftTop,
        5 => Orientation.LeftBottom, 6 => Orientation.RightTop, 7 => Orientation.RightBottom, _ => Orientation.TopLeft,
    };

    /// <summary>Camera fields LibRaw parsed from this file; capture date and source precision are left to the caller.</summary>
    internal ImageMetadata Metadata()
    {
        fixed (RawNative.Information* info = &Info)
        {
            return new ImageMetadata
            {
                Make = Text(info->Make), Model = Text(info->Model), NativeColorSpace = "RAW",
                SourceWidth = Info.Width, SourceHeight = Info.Height, Orientation = (int)Orientation,
                Iso = Positive(Info.Iso) is { } iso && iso <= uint.MaxValue ? (uint)iso : null,
                Exposure = Positive(Info.Exposure)?.ToString("0.######", CultureInfo.InvariantCulture) is { } time ? time + " s" : null,
                Aperture = Positive(Info.Aperture), FocalLength = Positive(Info.FocalLength),
            };
        }
    }

    /// <summary>The embedded JPEG preview bytes, or null when the file has none (or a non-JPEG one).</summary>
    internal byte[]? JpegThumbnail()
    {
        if (RawNative.UnpackThumbnail(_raw) != 0) return null;
        var preview = RawNative.MakeThumbnail(_raw, out _);
        if (preview == 0) return null;
        try
        {
            _token.ThrowIfCancellationRequested();
            var header = *(RawNative.Image*)preview;
            if (header.Type != 1 || header.Bytes == 0 || header.Bytes > 32 << 20) return null;
            return new ReadOnlySpan<byte>((void*)(preview + sizeof(RawNative.Image)), (int)header.Bytes).ToArray();
        }
        finally { RawNative.FreeImage(preview); }
    }

    /// <summary>The full RAW developed to RGB16 (camera WB, sRGB), not yet oriented.</summary>
    internal MagickImage Develop(ImageDecodeLimits limits)
    {
        _token.ThrowIfCancellationRequested();
        Check(RawNative.Unpack(_raw));
        Check(RawNative.Process(_raw));
        var pixels = RawNative.MakeImage(_raw, out var error);
        if (pixels == 0) { Check(error); throw new ImageDecodeException(ImageDecodeFailure.Corrupt, $"No {_name} pixels were returned."); }
        try
        {
            var header = *(RawNative.Image*)pixels;
            ImageDecoder.CheckLimits(new(header.Width, header.Height), limits);
            if (header.Type != 2 || header.Colors != 3 || header.Bits != 16
                || header.Bytes != (long)header.Width * header.Height * 6)
                throw new ImageDecodeException(ImageDecodeFailure.Corrupt, $"The {_name} pixel buffer is invalid.");
            _token.ThrowIfCancellationRequested();
            var image = new MagickImage();
            try
            {
                image.ReadPixels(new ReadOnlySpan<ushort>((void*)(pixels + sizeof(RawNative.Image)), (int)(header.Bytes / 2)),
                    new PixelReadSettings(header.Width, header.Height, StorageType.Quantum, PixelMapping.RGB));
                _token.ThrowIfCancellationRequested();
                return image;
            }
            catch { image.Dispose(); throw; }
        }
        finally { RawNative.FreeImage(pixels); }
    }

    /// <summary>Applies the source orientation once (unless the preview carries its own) and wraps the result.</summary>
    internal static DecodedImage Finish(MagickImage image, ImageSourceInfo source, Orientation orientation, ImageFileFormat format)
    {
        try
        {
            if (image.Orientation is Orientation.Undefined or Orientation.TopLeft) image.Orientation = orientation;
            var original = ImageDecoder.Orient(image);
            source = source with { ColorHandling = ImageColorManagement.Normalize(image, CancellationToken.None) };
            return new DecodedImage(image, format, 0, 1, source) { SourceOrientation = original };
        }
        catch { image.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (_raw != 0) { RawNative.Close(_raw); _raw = 0; }
        GC.KeepAlive(_progress);
        GC.KeepAlive(_data);
    }

    // A C string: LibRaw reads TIFF text with fgets, so bytes after the terminator can belong to the next tag.
    private static string? Text(byte* data)
    {
        var text = new ReadOnlySpan<byte>(data, 64);
        var end = text.IndexOf((byte)0);
        return ImageMetadata.Clean(Encoding.UTF8.GetString(end < 0 ? text : text[..end]));
    }
    private static double? Positive(float number) => float.IsFinite(number) && number > 0 ? number : null;
    private void Check(int error)
    {
        _token.ThrowIfCancellationRequested();
        if (error == 0) return;
        throw new ImageDecodeException(error is -100007 or -100012 or -100013 ? ImageDecodeFailure.TooLarge : ImageDecodeFailure.Corrupt,
            $"The {_name} RAW data could not be decoded.");
    }
}
