using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Animation;

namespace Picvium.Imaging.Tests;

// T1-FMT-B2a. Expected frames are written from the format specifications (browser behaviour): background disposal
// clears to transparent, APNG/WebP blend with straight alpha. Fixtures come from Pillow (FixtureGenerator), whose
// own readers are not used as the reference (see make_fixtures.py).
public sealed class AnimationDecodeTests : IDisposable
{
    private const string R = "ff0000ff", G = "00ff00ff", B = "0000ffff", W = "ffffffff", Y = "ffff00ff", T = "--------";
    private const string B128 = "0000ff80";
    // Sample points on the 32x24 fixtures: outside every block, and inside each block.
    private static readonly (int X, int Y)[] Points = [(1, 1), (8, 8), (20, 8), (8, 16), (24, 16)];

    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-animation-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string, int, int[], string[][]> Fixtures => new()
    {
        {
            // Full-canvas frames: none, background (clears everything), previous (back to cleared), none.
            "anim-dispose.gif", 3, [100, 200, 100, 300],
            [[R, R, R, R, R], [R, G, R, R, R], [T, T, B, T, T], [T, T, T, W, T]]
        },
        {
            // Sub-rectangle frames: the blue block is cleared to a transparent hole, the white block is undone
            // ("previous"), and the last frame's transparent pixels keep the restored red.
            "anim-partial.gif", 0, [100, 100, 100, 100, 100],
            [[R, R, R, R, R], [R, G, R, R, R], [R, G, B, R, R], [R, G, T, W, R], [R, G, T, R, Y]]
        },
        {
            // The grey default image is not part of the animation. Blend source/over, disposal none/background/previous.
            "anim-blend.png", 3, [100, 150, 200, 250],
            [[R, R, R, R, R], [R, G, R, R, R], [B128, B128, B128, B128, B128], [T, T, T, T, W]]
        },
        {
            // The first frame is an opaque block on a transparent canvas (engine defect case in T1-FMT-B1).
            "anim-alpha.webp", 0, [120, 80, 200],
            [[T, G, T, T, T], [B128, B128, B128, B128, B128], [T, T, T, T, W]]
        },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void FramesTimingAndPlayCountFollowTheSpecification(string file, int plays, int[] delays, string[][] frames)
    {
        var path = TestImages.FixturePath(file);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        using var animation = AnimationDecoder.Decode(path, CancellationToken.None);

        Assert.NotNull(animation);
        Assert.Equal(new ImagePixelSize(32, 24), animation.Size);
        Assert.Equal(frames.Length, animation.FrameCount);
        Assert.Equal(delays.Select(d => TimeSpan.FromMilliseconds(d)), animation.Delays);
        Assert.Equal(plays, animation.PlayCount);
        Assert.False(animation.IsTruncated);
        for (var i = 0; i < frames.Length; i++)
        {
            var bgra = CopyFrame(animation, i);
            for (var p = 0; p < Points.Length; p++)
                AssertPixel(frames[i][p], bgra, 32, Points[p], $"{file} frame {i} at {Points[p]}");
        }
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Theory]
    [InlineData("pillow-anim.gif")]
    [InlineData("pillow-anim.webp")]
    public void FullCanvasFramesKeepTheirColours(string file)
    {
        using var animation = AnimationDecoder.Decode(TestImages.FixturePath(file), CancellationToken.None);
        Assert.NotNull(animation);
        Assert.Equal(3, animation.FrameCount);
        Assert.Equal(0, animation.PlayCount);
        var first = CopyFrame(animation, 0);
        Assert.Equal([255, 0, 0, 255], TestImages.Rgba(first, 64, 16, 8));
        Assert.Equal([255, 255, 255, 255], TestImages.Rgba(first, 64, 48, 40));
        Assert.Equal([200, 120, 40, 255], TestImages.Rgba(CopyFrame(animation, 1), 64, 10, 10));
        Assert.Equal([40, 120, 200, 255], TestImages.Rgba(CopyFrame(animation, 2), 64, 10, 10));
    }

    [Theory]
    [InlineData("pillow.gif")]
    [InlineData("pillow-lossless.webp")]
    [InlineData("pillow.bmp")]
    public void StillImagesAreNotAnimations(string file)
        => Assert.Null(AnimationDecoder.Decode(TestImages.FixturePath(file), CancellationToken.None));

    [Fact]
    public void StillPngIsNotAnAnimation()
    {
        using var source = TestImages.Quadrants(8, 6);
        var path = Path.Combine(_folder, "still.png");
        source.Write(path, MagickFormat.Png);
        Assert.Null(AnimationDecoder.Decode(path, CancellationToken.None));
    }

    [Fact]
    public void DemuxersSplitFramesWithTheirAreasAndOperations()
    {
        var gif = GifDemuxer.Read(File.ReadAllBytes(TestImages.FixturePath("anim-partial.gif")))!;
        Assert.Equal(
            [new PixelRect(0, 0, 32, 24), new PixelRect(4, 4, 8, 8), new PixelRect(16, 4, 8, 8), new PixelRect(0, 0, 32, 24),
                new PixelRect(4, 12, 24, 8)],
            gif.Frames.Select(f => f.Area));
        Assert.Equal([FrameDisposal.None, FrameDisposal.None, FrameDisposal.Background, FrameDisposal.Previous, FrameDisposal.None],
            gif.Frames.Select(f => f.Disposal));

        var apng = ApngDemuxer.Read(File.ReadAllBytes(TestImages.FixturePath("anim-blend.png")))!;
        Assert.Equal(4, apng.Frames.Count); // the default image is skipped
        Assert.Equal([FrameBlend.Source, FrameBlend.Over, FrameBlend.Over, FrameBlend.Over], apng.Frames.Select(f => f.Blend));
        Assert.Equal(new PixelRect(4, 4, 24, 16), apng.Frames[3].Area);

        var webp = WebPDemuxer.Read(File.ReadAllBytes(TestImages.FixturePath("anim-alpha.webp")))!;
        Assert.Equal(3, webp.Frames.Count);
        Assert.Equal(new ImagePixelSize(32, 24), webp.Canvas);
        Assert.Null(WebPDemuxer.Read(File.ReadAllBytes(TestImages.FixturePath("pillow-lossless.webp"))));
        Assert.Null(ApngDemuxer.Read(File.ReadAllBytes(TestImages.FixturePath("pillow-anim.gif"))));
    }

    [Fact]
    public void FileCutInsideTheLastFrameKeepsTheCompleteFrames()
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath("anim-partial.gif"));
        var path = Path.Combine(_folder, "cut.gif");
        File.WriteAllBytes(path, bytes[..^12]);
        using var animation = AnimationDecoder.Decode(path, CancellationToken.None);
        Assert.NotNull(animation);
        Assert.True(animation.IsTruncated);
        Assert.Equal(4, animation.FrameCount);
        AssertPixel(W, CopyFrame(animation, 3), 32, (8, 16), "last complete frame");
    }

    [Fact]
    public void FileCutAfterTheFirstFrameIsShownAsAStill()
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath("anim-partial.gif"));
        // Cut a few bytes after the second image descriptor (0x2C at the start of a block, after frame 1's data).
        var second = Enumerable.Range(14, bytes.Length - 14).Where(i => bytes[i] == 0x2C && bytes[i - 1] == 0)
            .Skip(1).First();
        var cut = bytes[..(second + 14)];
        var container = GifDemuxer.Read(cut)!;
        Assert.Single(container.Frames);
        Assert.True(container.Truncated);
        var path = Path.Combine(_folder, "one-frame.gif");
        File.WriteAllBytes(path, cut);
        Assert.Null(AnimationDecoder.Decode(path, CancellationToken.None));
    }

    [Fact]
    public void AnimationsAboveTheMemoryLimitAreRejected()
    {
        // 5 frames of 32x24 BGRA need 15 360 bytes.
        var error = Assert.Throws<ImageDecodeException>(() => AnimationDecoder.Decode(TestImages.FixturePath("anim-partial.gif"),
            CancellationToken.None, new AnimationLimits(15_359, long.MaxValue)));
        Assert.Equal(ImageDecodeFailure.TooLarge, error.Failure);
        using var accepted = AnimationDecoder.Decode(TestImages.FixturePath("anim-partial.gif"), CancellationToken.None,
            new AnimationLimits(15_360, long.MaxValue));
        Assert.NotNull(accepted);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            AnimationDecoder.Decode(TestImages.FixturePath("anim-partial.gif"), CancellationToken.None,
                new AnimationLimits(long.MaxValue, 100))).Failure);
    }

    [Fact]
    public async Task CancelledRequestDoesNotDecode()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AnimationDecoder.DecodeAsync(TestImages.FixturePath("anim-partial.gif"), cancelled.Token));
    }

    [Fact]
    public void JpegXlAnimationRoundTrip()
    {
        // No independent JPEG XL encoder here: engine round trip only (FORMAT_SUPPORT_SCOPE.md).
        using var frames = new MagickImageCollection();
        foreach (var (red, green, blue) in new (byte, byte, byte)[] { (255, 0, 0), (0, 255, 0), (0, 0, 255) })
        {
            var frame = TestImages.Solid(red, green, blue, 20, 16);
            frame.AnimationDelay = 25;
            frame.AnimationTicksPerSecond = 100;
            frames.Add(frame);
        }
        frames[0].AnimationIterations = 4;
        frames[0].Quality = 100;
        var path = Path.Combine(_folder, "engine.jxl");
        frames.Write(path, MagickFormat.Jxl);

        using var animation = AnimationDecoder.Decode(path, CancellationToken.None);
        Assert.NotNull(animation);
        Assert.Equal(ImageFileFormat.JpegXl, animation.Format);
        using var streaming=AnimationDecoder.Open(path,TestContext.Current.CancellationToken,preferStreaming:true)!;
        Assert.True(streaming.IsStreaming); Assert.Equal(animation.Delays,streaming.Delays);
        for(var frame=0;frame<animation.FrameCount;frame++) Assert.Equal(animation.ReadFrame(frame,TestContext.Current.CancellationToken),streaming.ReadFrame(frame,TestContext.Current.CancellationToken));
        Assert.Equal(3, animation.FrameCount);
        Assert.All(animation.Delays, d => Assert.Equal(TimeSpan.FromMilliseconds(250), d));
        Assert.Equal(4, animation.PlayCount);
        Assert.Equal([0, 255, 0, 255], TestImages.Rgba(CopyFrame(animation, 1), 20, 5, 5));
    }

    [Fact]
    public void DisposedAnimationCannotBeCopied()
    {
        var animation = AnimationDecoder.Decode(TestImages.FixturePath("anim-partial.gif"), CancellationToken.None)!;
        animation.Dispose();
        animation.Dispose();
        Assert.Throws<ObjectDisposedException>(() => animation.CopyFrameTo(0, 1, 128));
    }

    private static byte[] CopyFrame(DecodedAnimation animation, int index)
    {
        var buffer = new byte[animation.Size.Width * animation.Size.Height * 4];
        unsafe
        {
            fixed (byte* pixels = buffer)
                animation.CopyFrameTo(index, (nint)pixels, animation.Size.Width * 4);
        }
        return buffer;
    }

    // Expected RRGGBBAA, or "--------" for any fully transparent pixel (its colour is undefined).
    private static void AssertPixel(string expected, byte[] bgra, int width, (int X, int Y) point, string because)
    {
        var actual = TestImages.Rgba(bgra, width, point.X, point.Y);
        if (expected == T)
        {
            Assert.True(actual[3] == 0, $"{because}: expected transparent, got {Convert.ToHexStringLower(actual)}");
            return;
        }
        var bytes = Convert.FromHexString(expected);
        for (var c = 0; c < 4; c++)
        {
            Assert.True(Math.Abs(actual[c] - bytes[c]) <= 1,
                $"{because}: expected {expected}, got {Convert.ToHexStringLower(actual)}");
        }
    }
}
