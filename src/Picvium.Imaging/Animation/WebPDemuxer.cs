using System.Buffers.Binary;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Animation;

/// <summary>
/// Splits an animated WebP (RIFF container spec: VP8X, ANIM, ANMF) into one still WebP per frame. The engine's own
/// animated reader loses the canvas transparency when a frame without alpha covers part of it (T1-FMT-B1), so the
/// app composes the frames itself.
/// </summary>
internal static class WebPDemuxer
{
    private const byte AnimationFlag = 0x02;
    private const byte AlphaFlag = 0x10;

    public static AnimationContainer? Read(byte[] data)
    {
        if (data.Length < 12 || !data.AsSpan().StartsWith("RIFF"u8) || !data.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            return null;
        var declared = 8 + (long)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        var end = (int)Math.Min(data.Length, declared);
        ImagePixelSize? canvas = null;
        var animated = false;
        var plays = 0;
        byte[]? profile = null;
        var frames = new List<EncodedFrame>();
        var truncated = false;
        var position = 12;
        while (position < end)
        {
            if (!TryReadChunk(data, position, end, out var type, out var payload, out var next))
            {
                truncated = true;
                break;
            }
            if (type.SequenceEqual("VP8X"u8) && payload.Length >= 10)
            {
                animated = (payload[0] & AnimationFlag) != 0;
                canvas = new ImagePixelSize(1 + UInt24(payload[4..]), 1 + UInt24(payload[7..]));
            }
            else if (type.SequenceEqual("ICCP"u8) && payload.Length <= 4194304) profile = payload.ToArray();
            else if (type.SequenceEqual("ANIM"u8) && payload.Length >= 6)
            {
                plays = BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]);
            }
            else if (type.SequenceEqual("ANMF"u8) && payload.Length >= 16)
            {
                if ((ulong)frames.Count >= EngineSecurityPolicy.ListLength)
                    throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The WebP has too many frames.");
                var area = new PixelRect(2 * UInt24(payload), 2 * UInt24(payload[3..]), 1 + UInt24(payload[6..]),
                    1 + UInt24(payload[9..]));
                var flags = payload[15];
                var still = StillImage(payload[16..], area);
                if (still is null)
                {
                    truncated = true;
                    break;
                }
                frames.Add(new EncodedFrame(area, TimeSpan.FromMilliseconds(UInt24(payload[12..])),
                    (flags & 1) != 0 ? FrameDisposal.Background : FrameDisposal.None,
                    (flags & 2) != 0 ? FrameBlend.Source : FrameBlend.Over, MagickFormat.WebP, still));
            }
            position = next;
        }
        if (!animated || canvas is null)
            return null;
        // ANIM loop count: number of plays, 0 = forever.
        return new AnimationContainer(canvas.Value, plays, frames.Select(f => f with { ColorProfile = profile }).ToArray(), truncated || data.Length < declared);
    }

    // Frame data is an optional ALPH chunk plus a VP8 or VP8L bitstream chunk (unknown chunks are ignored).
    private static byte[]? StillImage(ReadOnlySpan<byte> frameData, PixelRect area)
    {
        ReadOnlySpan<byte> alpha = default, bitstream = default;
        var lossless = false;
        var position = 0;
        while (position < frameData.Length)
        {
            if (!TryReadChunk(frameData, position, frameData.Length, out var type, out _, out var next))
                return null;
            var chunk = frameData[position..Math.Min(next, frameData.Length)];
            if (type.SequenceEqual("ALPH"u8))
                alpha = chunk;
            else if (type.SequenceEqual("VP8 "u8) || type.SequenceEqual("VP8L"u8))
            {
                bitstream = chunk;
                lossless = type[3] == (byte)'L';
            }
            position = next;
        }
        if (bitstream.IsEmpty)
            return null;
        using var output = new MemoryStream();
        output.Write("RIFF\0\0\0\0WEBP"u8);
        if (!lossless && !alpha.IsEmpty)
        {
            Span<byte> extended = stackalloc byte[18];
            "VP8X"u8.CopyTo(extended);
            BinaryPrimitives.WriteUInt32LittleEndian(extended[4..], 10);
            extended[8] = AlphaFlag;
            WriteUInt24(extended[12..], area.Width - 1);
            WriteUInt24(extended[15..], area.Height - 1);
            output.Write(extended);
            output.Write(alpha);
        }
        output.Write(bitstream);
        var image = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(4), (uint)(image.Length - 8));
        return image;
    }

    private static bool TryReadChunk(ReadOnlySpan<byte> data, int position, int end, out ReadOnlySpan<byte> type,
        out ReadOnlySpan<byte> payload, out int next)
    {
        type = payload = default;
        next = end;
        if (position + 8 > end)
            return false;
        var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
        if (position + 8 + (long)size > end)
            return false;
        type = data.Slice(position, 4);
        payload = data.Slice(position + 8, (int)size);
        next = position + 8 + (int)size + (int)(size & 1); // chunks are padded to even sizes
        return true;
    }

    private static int UInt24(ReadOnlySpan<byte> s) => s[0] | (s[1] << 8) | (s[2] << 16);

    private static void WriteUInt24(Span<byte> s, int value)
    {
        s[0] = (byte)value;
        s[1] = (byte)(value >> 8);
        s[2] = (byte)(value >> 16);
    }
}
