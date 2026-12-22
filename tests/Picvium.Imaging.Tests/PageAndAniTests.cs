using System.Buffers.Binary;
using System.Security.Cryptography;
using Picvium.Core.Imaging;
using Picvium.Imaging.Animation;

namespace Picvium.Imaging.Tests;

public sealed class PageAndAniTests
{
    [Theory]
    [InlineData("pillow-3page.tif", 1, 3, 200, 120, 40)]
    [InlineData("pillow-3page.tif", 2, 3, 40, 120, 200)]
    [InlineData("hand.dcx", 1, 2, 200, 120, 40)]
    public void SelectedPageKeepsItsPixels(string file, int page, int count, byte r, byte g, byte b)
    {
        using var image = ImageDecoder.Decode(TestImages.FixturePath(file), CancellationToken.None, page: page);
        Assert.Equal(page, image.Page);
        Assert.Equal(count, image.PageCount);
        Assert.Equal(new ImagePixelSize(64, 48), image.Size);
        Assert.Equal([r, g, b, 255], TestImages.Rgba(TestImages.CopyOut(image), 64, 8, 8));
    }

    [Theory]
    [InlineData(0, 16)]
    [InlineData(1, 48)]
    [InlineData(2, 32)]
    public void IconEntriesKeepDirectoryOrder(int page, int size)
    {
        using var image = ImageDecoder.Decode(TestImages.FixturePath("hand-3size.ico"), CancellationToken.None, page: page);
        Assert.Equal(page, image.Page);
        Assert.Equal(3, image.PageCount);
        Assert.Equal(new ImagePixelSize(size, size), image.Size);
        TestImages.AssertQuadrants(image, 0);
    }

    [Fact]
    public void IconDefaultSelectsLargestEntry()
    {
        using var image = ImageDecoder.Decode(TestImages.FixturePath("hand-3size.ico"), CancellationToken.None);
        Assert.Equal(1, image.Page);
        Assert.Equal(3, image.PageCount);
    }

    [Theory]
    [InlineData(0, 16)]
    [InlineData(1, 48)]
    [InlineData(2, 32)]
    public void CursorEntriesKeepDirectoryOrderAndDefaultToLargest(int page, int size)
    {
        using var image = ImageDecoder.Decode(TestImages.FixturePath("hand-3size.cur"), CancellationToken.None, page: page);
        Assert.Equal(page, image.Page);
        Assert.Equal(3, image.PageCount);
        Assert.Equal(new ImagePixelSize(size, size), image.Size);
        TestImages.AssertQuadrants(image, 0);
        using var defaultImage = ImageDecoder.Decode(TestImages.FixturePath("hand-3size.cur"), CancellationToken.None);
        Assert.Equal(1, defaultImage.Page);
        Assert.Equal(new ImagePixelSize(48, 48), defaultImage.Size);
    }

    [Theory]
    [InlineData("hand-3size.ico", -1)]
    [InlineData("hand-3size.ico", 3)]
    [InlineData("pillow-3page.tif", 3)]
    [InlineData("pillow.bmp", 1)]
    public void InvalidPageIsRejected(string file, int page)
        => Assert.Throws<ArgumentOutOfRangeException>(() => ImageDecoder.Decode(TestImages.FixturePath(file),
            CancellationToken.None, page: page));

    [Theory]
    [InlineData("anim-sequence.ani", 4)]
    [InlineData("anim-natural.ani", 3)]
    public void AniUsesDeclaredOrderRateAndLargestEntry(string file, int count)
    {
        var path = TestImages.FixturePath(file);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var container = AniDemuxer.Read(File.ReadAllBytes(path))!;
        Assert.Equal(ImageFileFormat.Ani, ImageFormats.Detect(File.ReadAllBytes(path).AsSpan(0, 128), ".bin"));
        Assert.All(container.Frames, frame => Assert.Equal(1U, frame.Entry));
        using var animation = AnimationDecoder.Decode(path, CancellationToken.None);
        Assert.NotNull(animation);
        Assert.Equal(new ImagePixelSize(32, 32), animation.Size);
        Assert.Equal(count, animation.FrameCount);
        Assert.Equal(0, animation.PlayCount);
        Assert.False(animation.IsTruncated);
        int[] delays = count == 4 ? [100, 200, 100, 500] : [200, 200, 200];
        byte[][] colors = [[255, 0, 0, 255], [0, 255, 0, 255], [0, 0, 255, 255], [0, 255, 0, 255]];
        for (var frame = 0; frame < count; frame++)
        {
            Assert.InRange((animation.Delays[frame] - TimeSpan.FromMilliseconds(delays[frame])).TotalMilliseconds, -0.001, 0.001);
            var pixels = CopyFrame(animation, frame);
            Assert.Equal(colors[frame], TestImages.Rgba(pixels, 32, 8, 8));
        }
        using var still = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Ani, still.Format);
        Assert.Equal([255, 0, 0, 255], TestImages.Rgba(TestImages.CopyOut(still), 32, 8, 8));
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Theory]
    [InlineData("sequence")]
    [InlineData("steps")]
    [InlineData("icon-offset")]
    public void DamagedAniDoesNotSilentlyReorderItsTiming(string damage)
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath("anim-sequence.ani"));
        if (damage == "sequence")
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.AsSpan().IndexOf("seq "u8) + 12), 99);
        else if (damage == "steps")
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.AsSpan().IndexOf("anih"u8) + 16), 10001);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.AsSpan().IndexOf("icon"u8) + 8 + 18), uint.MaxValue);
        var error = Assert.Throws<ImageDecodeException>(() => AniDemuxer.Read(bytes));
        Assert.Equal(damage == "steps" ? ImageDecodeFailure.TooLarge : ImageDecodeFailure.Corrupt, error.Failure);
    }

    private static unsafe byte[] CopyFrame(DecodedAnimation animation, int index)
    {
        var bytes = new byte[animation.Size.Width * animation.Size.Height * 4];
        fixed (byte* pixels = bytes)
            animation.CopyFrameTo(index, (nint)pixels, animation.Size.Width * 4);
        return bytes;
    }
}
