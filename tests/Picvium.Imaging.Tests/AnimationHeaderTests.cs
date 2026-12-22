using System.Buffers.Binary;

namespace Picvium.Imaging.Tests;

public sealed class AnimationHeaderTests
{
    [Fact]
    public void OnlyAnUnambiguousFirstPngImageCanSkipTheFullRead()
    {
        var header = new byte[ImageFormats.HeaderLength];
        var animated = File.ReadAllBytes(TestImages.FixturePath("anim-blend.png"));
        // Keep the signature and IHDR, then simulate a long static IDAT.
        animated.AsSpan(0, 33).CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(33), 8_000_000);
        "IDAT"u8.CopyTo(header.AsSpan(37));
        Assert.True(AnimationDecoder.IsStillRasterHeader(header, 8_000_057));
        Assert.False(AnimationDecoder.IsStillRasterHeader(header, 4096));
        Assert.False(AnimationDecoder.IsStillRasterHeader(header.AsSpan(0, 40), 8_000_057));
        "iCCP"u8.CopyTo(header.AsSpan(37));
        Assert.False(AnimationDecoder.IsStillRasterHeader(header, 8_100_000));
    }

    [Theory]
    [InlineData("anim-blend.png", false)]
    [InlineData("anim-alpha.webp", false)]
    [InlineData("pillow-anim.webp", false)]
    [InlineData("pillow-lossless.webp", true)]
    public void ProbeAndPlaybackAgreeOnRealPngAndWebPFiles(string name, bool still)
    {
        var path = TestImages.FixturePath(name);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(still, AnimationDecoder.IsStillRasterHeader(bytes.AsSpan(0, Math.Min(bytes.Length, ImageFormats.HeaderLength)), bytes.Length));
        using var animation = AnimationDecoder.Open(path, TestContext.Current.CancellationToken);
        Assert.Equal(still, animation is null);
    }
}
