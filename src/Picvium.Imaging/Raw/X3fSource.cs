using System.Buffers.Binary;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Raw;

/// <summary>Bounded X3F header/directory preflight before the native parser (LibRaw 0.22.2 X3F layout).</summary>
internal static class X3fSource
{
    internal static void Validate(Stream stream, ImageDecodeLimits limits, CancellationToken token)
    {
        var previous = stream.Position;
        try
        {
            if (stream.Length > RawTiffMetadata.MaxFileBytes) TooLarge();
            if (stream.Length < 56) Corrupt();
            Span<byte> header = stackalloc byte[52];
            stream.Position = 0;
            stream.ReadExactly(header);
            if (!header[..4].SequenceEqual("FOVb"u8)) Corrupt();
            var version = U32(header[4..]);
            if (version < 0x20000 || version >= 0x50000)
                throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "This X3F version is not supported.");
            var dimensionOffset = version < 0x40000 ? 28 : 40;
            Size(header[dimensionOffset..], limits);
            Span<byte> word = stackalloc byte[4];
            stream.Position = stream.Length - 4;
            stream.ReadExactly(word);
            var directory = U32(word);
            if (directory < 40 || (long)directory + 12 > stream.Length - 4) Corrupt();
            stream.Position = directory;
            Span<byte> entry = stackalloc byte[12];
            stream.ReadExactly(entry);
            if (!entry[..4].SequenceEqual("SECd"u8)) Corrupt();
            var count = U32(entry[8..]);
            if (count > 50) TooLarge(); // the native parser also limits its directory to 50 entries
            if (count == 0 || directory + 12L + count * 12L > stream.Length - 4) Corrupt();
            Span<byte> section = stackalloc byte[28];
            for (var i = 0u; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                stream.Position = directory + 12L + i * 12L;
                stream.ReadExactly(entry);
                var offset = U32(entry); var bytes = U32(entry[4..]);
                if (offset < 40 || bytes < 8 || (long)offset + bytes > directory) Corrupt();
                stream.Position = offset;
                stream.ReadExactly(section[..8]);
                if (section[..4].SequenceEqual("SECi"u8))
                {
                    if (bytes < 28) Corrupt();
                    stream.ReadExactly(section[8..]);
                    Size(section[16..], limits); // every image, including the thumbnail and other sensor planes
                }
            }
            token.ThrowIfCancellationRequested();
        }
        catch (EndOfStreamException ex) { throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The X3F header is truncated.", ex); }
        finally { stream.Position = previous; }
    }
    private static uint U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
    private static void Size(ReadOnlySpan<byte> data, ImageDecodeLimits limits)
    {
        var width = U32(data); var height = U32(data[4..]);
        if (width == 0 || height == 0) Corrupt();
        if (width > int.MaxValue || height > int.MaxValue) TooLarge();
        ImageDecoder.CheckLimits(new ImagePixelSize((int)width, (int)height), limits);
    }
    private static void Corrupt() => throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The X3F directory is invalid.");
    private static void TooLarge() => throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The X3F file exceeds a decoding limit.");
}
