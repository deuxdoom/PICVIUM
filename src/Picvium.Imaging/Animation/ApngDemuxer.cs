using System.Buffers.Binary;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Animation;

/// <summary>
/// Splits an APNG into one plain PNG per frame (APNG 1.0 spec): IHDR with the frame size, the chunks that precede
/// the image data (palette, transparency, colour space), the frame's IDAT/fdAT data as IDAT, IEND. The engine's
/// own APNG coder needs ffmpeg, which the policy denies (D-030).
/// </summary>
internal static class ApngDemuxer
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static AnimationContainer? Read(byte[] data, long maxEncodedBytes = 256L << 20)
    {
        if (!data.AsSpan().StartsWith(Signature))
            return null;
        byte[]? header = null; // IHDR payload
        int? plays = null;
        var shared = new List<(int Offset, int Length)>(); // whole chunks copied into every frame
        var frames = new List<EncodedFrame>();
        long encodedBytes = 0;
        Control? current = null;
        using var imageData = new MemoryStream();
        var seenImageData = false;
        var truncated = true;

        var position = Signature.Length;
        while (position + 12 <= data.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            if (length > int.MaxValue || position + 12 + (long)length > data.Length)
                break;
            var type = data.AsSpan(position + 4, 4);
            var payload = data.AsSpan(position + 8, (int)length);
            var chunkLength = 12 + (int)length;
            if (type.SequenceEqual("IHDR"u8) && length == 13)
            {
                header = payload.ToArray();
            }
            else if (type.SequenceEqual("acTL"u8) && length == 8)
            {
                plays = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(payload[4..]), int.MaxValue);
            }
            else if (type.SequenceEqual("fcTL"u8) && length == 26)
            {
                Finish(current, imageData, header, data, shared, frames, ref encodedBytes, maxEncodedBytes);
                current = Control.Parse(payload);
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                seenImageData = true;
                // The default image belongs to the animation only when an fcTL came before it.
                if (current is not null)
                    imageData.Write(payload);
            }
            else if (type.SequenceEqual("fdAT"u8) && length >= 4)
            {
                if (current is not null)
                    imageData.Write(payload[4..]);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                truncated = false;
                break;
            }
            else if (!seenImageData)
            {
                shared.Add((position, chunkLength));
            }
            position += chunkLength;
        }
        if (!truncated)
            Finish(current, imageData, header, data, shared, frames, ref encodedBytes, maxEncodedBytes);
        if (header is null || plays is null)
            return null;
        var canvas = new ImagePixelSize((int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header), int.MaxValue),
            (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)), int.MaxValue));
        return new AnimationContainer(canvas, plays.Value, frames, truncated);
    }

    private static void Finish(Control? control, MemoryStream imageData, byte[]? header, byte[] data,
        List<(int Offset, int Length)> shared, List<EncodedFrame> frames, ref long encodedBytes, long maxEncodedBytes)
    {
        if (control is null || header is null || imageData.Length == 0)
        {
            imageData.SetLength(0);
            return;
        }
        // Shared chunks are repeated in every standalone PNG. Bound that amplification before copying or allocating.
        var frameBytes = 57L + imageData.Length + shared.Sum(chunk => (long)chunk.Length);
        if ((ulong)frames.Count >= EngineSecurityPolicy.ListLength || frameBytes > maxEncodedBytes - encodedBytes)
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The APNG exceeds its frame or encoded-data limit.");
        encodedBytes += frameBytes;
        using var png = new MemoryStream();
        png.Write(Signature);
        var frameHeader = header.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(frameHeader, (uint)control.Area.Width);
        BinaryPrimitives.WriteUInt32BigEndian(frameHeader.AsSpan(4), (uint)control.Area.Height);
        WriteChunk(png, "IHDR"u8, frameHeader);
        foreach (var (offset, length) in shared)
            png.Write(data, offset, length);
        WriteChunk(png, "IDAT"u8, imageData.GetBuffer().AsSpan(0, (int)imageData.Length));
        WriteChunk(png, "IEND"u8, []);
        frames.Add(new EncodedFrame(control.Area, control.Delay, control.Disposal, control.Blend, MagickFormat.Png,
            png.ToArray()));
        imageData.SetLength(0);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)payload.Length);
        output.Write(number);
        output.Write(type);
        output.Write(payload);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32.Compute(type, payload));
        output.Write(number);
    }

    private sealed record Control(PixelRect Area, TimeSpan Delay, FrameDisposal Disposal, FrameBlend Blend)
    {
        // fcTL: sequence, width, height, x, y (uint32), delay numerator/denominator (uint16), dispose, blend (byte).
        public static Control Parse(ReadOnlySpan<byte> p)
        {
            static int Int(ReadOnlySpan<byte> s) => (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(s), int.MaxValue);
            var numerator = BinaryPrimitives.ReadUInt16BigEndian(p[20..]);
            var denominator = BinaryPrimitives.ReadUInt16BigEndian(p[22..]);
            return new Control(new PixelRect(Int(p[12..]), Int(p[16..]), Int(p[4..]), Int(p[8..])),
                TimeSpan.FromMilliseconds(numerator * 1000.0 / (denominator == 0 ? 100 : denominator)),
                p[24] switch { 1 => FrameDisposal.Background, 2 => FrameDisposal.Previous, _ => FrameDisposal.None },
                p[25] == 1 ? FrameBlend.Over : FrameBlend.Source);
        }
    }
}

/// <summary>CRC-32 (ISO 3309) over chunk type and data, as PNG requires.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = CreateTable();

    public static uint Compute(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
        => ~Update(Update(0xFFFFFFFF, type), payload);

    private static uint Update(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
