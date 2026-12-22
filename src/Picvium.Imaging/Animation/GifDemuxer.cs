using System.Buffers.Binary;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Animation;

/// <summary>
/// Splits a GIF into one single-frame GIF per image descriptor, keeping the LZW data untouched (GIF89a spec).
/// The engine decodes each one; the app composes them, so the engine never holds more than one frame.
/// </summary>
internal static class GifDemuxer
{
    private static ReadOnlySpan<byte> Netscape => "NETSCAPE2.0"u8;
    private static ReadOnlySpan<byte> AnimExts => "ANIMEXTS1.0"u8;

    public static AnimationContainer? Read(byte[] data)
    {
        if (data.Length < 13 || !(data.AsSpan().StartsWith("GIF87a"u8) || data.AsSpan().StartsWith("GIF89a"u8)))
            return null;
        var screenWidth = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
        var screenHeight = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        var screenFlags = data[10];
        var globalTable = (screenFlags & 0x80) != 0 ? 3 << ((screenFlags & 7) + 1) : 0;
        if (13 + globalTable > data.Length)
            return null;
        var position = 13 + globalTable;

        int? loop = null;
        var delay = TimeSpan.Zero;
        var disposal = FrameDisposal.None;
        int? transparentIndex = null;
        var frames = new List<EncodedFrame>();
        var truncated = true;
        while (position < data.Length)
        {
            var introducer = data[position];
            if (introducer == 0x3B)
            {
                truncated = false;
                break;
            }
            if (introducer == 0x21 && position + 1 < data.Length)
            {
                var label = data[position + 1];
                var blocks = position + 2;
                if (label == 0xF9 && blocks + 5 < data.Length && data[blocks] >= 4)
                {
                    var flags = data[blocks + 1];
                    disposal = ((flags >> 2) & 7) switch
                    {
                        2 => FrameDisposal.Background,
                        3 => FrameDisposal.Previous,
                        _ => FrameDisposal.None,
                    };
                    delay = TimeSpan.FromMilliseconds(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(blocks + 2)) * 10);
                    transparentIndex = (flags & 1) != 0 ? data[blocks + 4] : null;
                }
                else if (label == 0xFF && blocks + 16 < data.Length && data[blocks] == 11
                    && (data.AsSpan(blocks + 1, 11).SequenceEqual(Netscape) || data.AsSpan(blocks + 1, 11).SequenceEqual(AnimExts))
                    && data[blocks + 12] >= 3 && data[blocks + 13] == 1)
                {
                    loop = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(blocks + 14));
                }
                position = SkipSubBlocks(data, blocks);
                if (position < 0)
                    break;
                continue;
            }
            if (introducer != 0x2C || position + 10 > data.Length)
                break;

            var descriptor = data.AsSpan(position + 1, 9);
            var area = new PixelRect(BinaryPrimitives.ReadUInt16LittleEndian(descriptor),
                BinaryPrimitives.ReadUInt16LittleEndian(descriptor[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(descriptor[4..]),
                BinaryPrimitives.ReadUInt16LittleEndian(descriptor[6..]));
            var imageFlags = descriptor[8];
            var localTable = (imageFlags & 0x80) != 0 ? 3 << ((imageFlags & 7) + 1) : 0;
            var tableStart = position + 10;
            var lzwStart = tableStart + localTable;
            if (lzwStart >= data.Length)
                break;
            var end = SkipSubBlocks(data, lzwStart + 1);
            if (end < 0)
                break; // image data cut off: the frame is dropped
            if (area.Width > 0 && area.Height > 0)
            {
                if ((ulong)frames.Count >= EngineSecurityPolicy.ListLength)
                    throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The GIF has too many frames.");
                frames.Add(new EncodedFrame(area, delay, disposal, FrameBlend.Over, MagickFormat.Gif,
                    SingleFrame(data, area, globalTable, screenFlags, imageFlags, data.AsSpan(tableStart, localTable),
                        data.AsSpan(lzwStart, end - lzwStart), transparentIndex)));
            }
            delay = TimeSpan.Zero;
            disposal = FrameDisposal.None;
            transparentIndex = null;
            position = end;
        }

        var canvas = screenWidth > 0 && screenHeight > 0
            ? new ImagePixelSize(screenWidth, screenHeight)
            : frames.Count > 0 ? new ImagePixelSize(frames[0].Area.X + frames[0].Area.Width, frames[0].Area.Y + frames[0].Area.Height)
            : default;
        // NETSCAPE loop n repeats the animation n more times (n + 1 plays, as browsers and the engine count);
        // no extension means one play.
        var plays = loop switch { null => 1, 0 => 0, var n => n.Value + 1 };
        return new AnimationContainer(canvas, plays, frames, truncated);
    }

    // Returns the position after the block terminator, or -1 when the data ends first.
    private static int SkipSubBlocks(byte[] data, int position)
    {
        while (position < data.Length)
        {
            var size = data[position];
            position += 1 + size;
            if (size == 0)
                return position;
        }
        return -1;
    }

    private static byte[] SingleFrame(byte[] data, PixelRect area, int globalTable, byte screenFlags, byte imageFlags,
        ReadOnlySpan<byte> localTable, ReadOnlySpan<byte> lzw, int? transparentIndex)
    {
        using var output = new MemoryStream(32 + globalTable + localTable.Length + lzw.Length);
        Span<byte> header = stackalloc byte[13];
        "GIF89a"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)area.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)area.Height);
        header[10] = (byte)(screenFlags & 0x87); // global table flag and size only
        output.Write(header);
        output.Write(data, 13, globalTable);
        if (transparentIndex is { } index)
            output.Write([0x21, 0xF9, 4, 1, 0, 0, (byte)index, 0]);
        Span<byte> descriptor = stackalloc byte[10];
        descriptor[0] = 0x2C;
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor[5..], (ushort)area.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(descriptor[7..], (ushort)area.Height);
        descriptor[9] = imageFlags;
        output.Write(descriptor);
        output.Write(localTable);
        output.Write(lzw);
        output.WriteByte(0x3B);
        return output.ToArray();
    }
}
