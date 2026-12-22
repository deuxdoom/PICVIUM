using Picvium.Core.Imaging;
using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class AnimationCanvasTests
{
    private static readonly byte[] Red = [0, 0, 255, 255];
    private static readonly byte[] Green = [0, 255, 0, 255];
    private static readonly byte[] Clear = [0, 0, 0, 0];

    [Fact]
    public void BackgroundDisposalClearsOnlyTheFrameAreaBeforeTheNextFrame()
    {
        var canvas = new AnimationCanvas(new ImagePixelSize(4, 2));
        canvas.Draw(Fill(4, 2, Red), new PixelRect(0, 0, 4, 2), FrameBlend.Source, FrameDisposal.None);
        canvas.Draw(Fill(2, 1, Green), new PixelRect(1, 0, 2, 1), FrameBlend.Over, FrameDisposal.Background);
        Assert.Equal(Green, Pixel(canvas, 1, 0)); // still visible until the next frame
        canvas.Draw(Fill(1, 1, Clear), new PixelRect(3, 1, 1, 1), FrameBlend.Over, FrameDisposal.None);
        Assert.Equal(Clear, Pixel(canvas, 1, 0));
        Assert.Equal(Clear, Pixel(canvas, 2, 0));
        Assert.Equal(Red, Pixel(canvas, 0, 0));
        Assert.Equal(Red, Pixel(canvas, 3, 1)); // a transparent "over" frame leaves the canvas alone
    }

    [Fact]
    public void PreviousDisposalRestoresTheAreaAsItWas()
    {
        var canvas = new AnimationCanvas(new ImagePixelSize(2, 1));
        canvas.Draw(Fill(2, 1, Red), new PixelRect(0, 0, 2, 1), FrameBlend.Source, FrameDisposal.None);
        canvas.Draw(Fill(1, 1, Green), new PixelRect(1, 0, 1, 1), FrameBlend.Source, FrameDisposal.Previous);
        Assert.Equal(Green, Pixel(canvas, 1, 0));
        canvas.Draw(Fill(1, 1, Clear), new PixelRect(0, 0, 1, 1), FrameBlend.Over, FrameDisposal.None);
        Assert.Equal(Red, Pixel(canvas, 1, 0));
    }

    [Fact]
    public void PreviousDisposalOnTheFirstFrameActsLikeBackground()
    {
        var canvas = new AnimationCanvas(new ImagePixelSize(1, 1));
        canvas.Draw(Fill(1, 1, Red), new PixelRect(0, 0, 1, 1), FrameBlend.Source, FrameDisposal.Previous);
        canvas.Draw(Fill(1, 1, Clear), new PixelRect(0, 0, 1, 1), FrameBlend.Over, FrameDisposal.None);
        Assert.Equal(Clear, Pixel(canvas, 0, 0));
    }

    [Theory]
    // source BGRA, destination BGRA, expected (straight alpha "over", rounded)
    [InlineData(new byte[] { 255, 0, 0, 128 }, new byte[] { 0, 0, 255, 255 }, new byte[] { 128, 0, 127, 255 })]
    [InlineData(new byte[] { 255, 0, 0, 128 }, new byte[] { 0, 0, 0, 0 }, new byte[] { 255, 0, 0, 128 })]
    [InlineData(new byte[] { 255, 0, 0, 128 }, new byte[] { 0, 0, 255, 128 }, new byte[] { 170, 0, 85, 192 })]
    [InlineData(new byte[] { 10, 20, 30, 0 }, new byte[] { 1, 2, 3, 4 }, new byte[] { 1, 2, 3, 4 })]
    [InlineData(new byte[] { 10, 20, 30, 255 }, new byte[] { 1, 2, 3, 4 }, new byte[] { 10, 20, 30, 255 })]
    public void OverBlendsStraightAlpha(byte[] source, byte[] destination, byte[] expected)
    {
        var canvas = new AnimationCanvas(new ImagePixelSize(1, 1));
        canvas.Draw(destination, new PixelRect(0, 0, 1, 1), FrameBlend.Source, FrameDisposal.None);
        canvas.Draw(source, new PixelRect(0, 0, 1, 1), FrameBlend.Over, FrameDisposal.None);
        Assert.Equal(expected, Pixel(canvas, 0, 0));
    }

    [Fact]
    public void SourceBlendReplacesAlphaToo()
    {
        var canvas = new AnimationCanvas(new ImagePixelSize(1, 1));
        canvas.Draw(Fill(1, 1, Red), new PixelRect(0, 0, 1, 1), FrameBlend.Source, FrameDisposal.None);
        canvas.Draw(Fill(1, 1, Clear), new PixelRect(0, 0, 1, 1), FrameBlend.Source, FrameDisposal.None);
        Assert.Equal(Clear, Pixel(canvas, 0, 0));
    }

    [Fact]
    public void FramesOutsideTheCanvasAreClipped()
    {
        var canvas = new AnimationCanvas(new ImagePixelSize(2, 2));
        // 3x3 frame at (1,1): only its top-left pixel lands on the canvas.
        var frame = Fill(3, 3, Green);
        Red.CopyTo(frame, 0);
        canvas.Draw(frame, new PixelRect(1, 1, 3, 3), FrameBlend.Source, FrameDisposal.Background);
        Assert.Equal(Red, Pixel(canvas, 1, 1));
        Assert.Equal(Clear, Pixel(canvas, 0, 0));
        canvas.Draw(Fill(1, 1, Clear), new PixelRect(-5, -5, 1, 1), FrameBlend.Over, FrameDisposal.None);
        Assert.Equal(Clear, Pixel(canvas, 1, 1));
    }

    private static byte[] Fill(int width, int height, byte[] bgra)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
            bgra.CopyTo(pixels, i);
        return pixels;
    }

    private static byte[] Pixel(AnimationCanvas canvas, int x, int y)
        => canvas.Pixels.Slice((y * canvas.Size.Width + x) * 4, 4).ToArray();
}

public sealed class AnimationPlaybackTests
{
    private static readonly TimeSpan[] Delays =
        [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(300)];

    [Fact]
    public void FinitePlayCountStopsOnTheLastFrame()
    {
        var playback = new AnimationPlayback(Delays, playCount: 2);
        var shown = new List<int> { playback.FrameIndex };
        while (playback.Advance())
            shown.Add(playback.FrameIndex);
        Assert.Equal([0, 1, 2, 0, 1, 2], shown);
        Assert.True(playback.IsFinished);
        Assert.Equal(2, playback.FrameIndex);
        Assert.False(playback.Advance());

        playback.Restart();
        Assert.False(playback.IsFinished);
        Assert.Equal(0, playback.FrameIndex);
        Assert.Equal(TimeSpan.FromMilliseconds(100), playback.CurrentDelay);
    }

    [Fact]
    public void ZeroPlayCountRepeatsForever()
    {
        var playback = new AnimationPlayback(Delays, playCount: 0);
        for (var i = 1; i <= 3_000; i++)
        {
            Assert.True(playback.Advance());
            Assert.Equal(i % 3, playback.FrameIndex);
        }
        Assert.False(playback.IsFinished);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(10, 100)]
    [InlineData(11, 11)]
    [InlineData(20, 20)]
    [InlineData(1000, 1000)]
    public void ShortDelaysAreShownLikeBrowsersDo(int requested, int shown)
        => Assert.Equal(TimeSpan.FromMilliseconds(shown), FrameDelay.Normalize(TimeSpan.FromMilliseconds(requested)));
}
