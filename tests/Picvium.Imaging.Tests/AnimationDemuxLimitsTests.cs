using System.Buffers.Binary;
using System.Security.Cryptography;
using Picvium.Imaging.Animation;

namespace Picvium.Imaging.Tests;

public sealed class AnimationDemuxLimitsTests
{
    [Theory]
    [InlineData("gif")]
    [InlineData("apng")]
    [InlineData("webp")]
    public void FrameLimitIsEnforcedBeforeNativeDecode(string format)
    {
        var accepted = Make(format, (int)EngineSecurityPolicy.ListLength);
        Assert.Equal((int)EngineSecurityPolicy.ListLength, Read(format, accepted)!.Frames.Count);
        var excessive = Make(format, (int)EngineSecurityPolicy.ListLength + 1);
        var before = SHA256.HashData(excessive);
        var error = Assert.Throws<ImageDecodeException>(() => Read(format, excessive));
        Assert.Equal(ImageDecodeFailure.TooLarge, error.Failure);
        Assert.Equal(before, SHA256.HashData(excessive));
    }

    [Fact]
    public void ApngSharedChunksCannotAmplifyPastTheEncodedBudget()
    {
        var two = Png(2, 1024);
        var frames = ApngDemuxer.Read(two)!.Frames;
        var budget = frames.Sum(f => (long)f.Image.Length);
        Assert.Equal(2, ApngDemuxer.Read(two, budget)!.Frames.Count);
        var three = Png(3, 1024);
        Assert.True(three.Length < budget); // The original file fits; repeated metadata is what exceeds the budget.
        var before = SHA256.HashData(three);
        Assert.Equal(ImageDecodeFailure.TooLarge,
            Assert.Throws<ImageDecodeException>(() => ApngDemuxer.Read(three, budget)).Failure);
        Assert.Equal(before, SHA256.HashData(three));
    }

    private static AnimationContainer? Read(string format, byte[] data) => format switch
    {
        "gif" => GifDemuxer.Read(data),
        "apng" => ApngDemuxer.Read(data),
        _ => WebPDemuxer.Read(data),
    };

    // Minimal containers exercise the managed parser only; compressed pixels never reach the native engine.
    private static byte[] Make(string format, int count) => format switch
    {
        "gif" => Gif(count), "apng" => Png(count, 0), _ => WebP(count),
    };

    private static byte[] Gif(int count)
    {
        using var output = new MemoryStream();
        output.Write("GIF89a"u8);
        output.Write([1, 0, 1, 0, 0, 0, 0]);
        for (var i = 0; i < count; i++)
            output.Write([0x2c, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0]);
        output.WriteByte(0x3b);
        return output.ToArray();
    }

    private static byte[] Png(int count, int sharedBytes)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, 1);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
        header[8] = 8; header[9] = 2;
        PngChunk(output, "IHDR"u8, header);
        var animation = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(animation, (uint)count);
        PngChunk(output, "acTL"u8, animation);
        if (sharedBytes > 0) PngChunk(output, "tEXt"u8, new byte[sharedBytes]);
        var control = new byte[26];
        BinaryPrimitives.WriteUInt32BigEndian(control.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(control.AsSpan(8), 1);
        for (var i = 0; i < count; i++)
        {
            PngChunk(output, "fcTL"u8, control);
            PngChunk(output, "fdAT"u8, [0, 0, 0, 0, 0]);
        }
        PngChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void PngChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(word, (uint)payload.Length);
        output.Write(word); output.Write(type); output.Write(payload);
        BinaryPrimitives.WriteUInt32BigEndian(word, Crc32.Compute(type, payload));
        output.Write(word);
    }

    private static byte[] WebP(int count)
    {
        using var output = new MemoryStream();
        output.Write("RIFF\0\0\0\0WEBP"u8);
        RiffChunk(output, "VP8X"u8, [2, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        RiffChunk(output, "ANIM"u8, new byte[6]);
        using var frame = new MemoryStream();
        frame.Write(new byte[16]);
        RiffChunk(frame, "VP8L"u8, [0]);
        var data = frame.ToArray();
        for (var i = 0; i < count; i++) RiffChunk(output, "ANMF"u8, data);
        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }

    private static void RiffChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        output.Write(type);
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)payload.Length);
        output.Write(word); output.Write(payload);
        if ((payload.Length & 1) != 0) output.WriteByte(0);
    }
}
