using Picvium.Core.Imaging;
using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class ViewFitTests
{
    private const double Tolerance = 1e-9;

    [Fact]
    public void LandscapeImageIsLimitedByWidth()
    {
        var zoom = ViewFit.FitZoom(new ImagePixelSize(4000, 2000), new DipSize(1000, 800), 1.0, allowUpscale: false);
        Assert.Equal(0.25, zoom, Tolerance);
        Assert.Equal(new DipSize(1000, 500), ViewFit.DisplaySize(new ImagePixelSize(4000, 2000), zoom, 1.0));
    }

    [Fact]
    public void PortraitImageIsLimitedByHeight()
    {
        var zoom = ViewFit.FitZoom(new ImagePixelSize(1000, 4000), new DipSize(1000, 800), 1.0, allowUpscale: false);
        Assert.Equal(0.2, zoom, Tolerance);
    }

    [Fact]
    public void SmallImageStaysAtActualSizeByDefault()
    {
        var zoom = ViewFit.FitZoom(new ImagePixelSize(200, 100), new DipSize(1000, 800), 1.0, allowUpscale: false);
        Assert.Equal(1.0, zoom, Tolerance);
    }

    [Fact]
    public void SmallImageFillsViewportWhenUpscaleIsAllowed()
    {
        var zoom = ViewFit.FitZoom(new ImagePixelSize(200, 100), new DipSize(1000, 800), 1.0, allowUpscale: true);
        Assert.Equal(5.0, zoom, Tolerance);
    }

    [Fact]
    public void ZoomIsMeasuredInDevicePixelsAtHighDpi()
    {
        // 1000x800 DIP at 150% is 1500x1200 device pixels: a 1500x1000 image fits at exactly 100%.
        var image = new ImagePixelSize(1500, 1000);
        var zoom = ViewFit.FitZoom(image, new DipSize(1000, 800), 1.5, allowUpscale: false);
        Assert.Equal(1.0, zoom, Tolerance);
        var display = ViewFit.DisplaySize(image, zoom, 1.5);
        Assert.Equal(1000, display.Width, Tolerance);
        Assert.Equal(666.666666666, display.Height, 1e-6);
    }

    [Theory]
    [InlineData(0, 100, 500, 500)]
    [InlineData(100, 100, 0, 500)]
    [InlineData(100, 100, 500, double.NaN)]
    public void NothingToShowGivesZeroZoom(int imageWidth, int imageHeight, double viewportWidth, double viewportHeight)
    {
        var zoom = ViewFit.FitZoom(new ImagePixelSize(imageWidth, imageHeight), new DipSize(viewportWidth, viewportHeight),
            1.0, allowUpscale: false);
        Assert.Equal(0, zoom);
    }

    [Fact]
    public void InvalidScalingIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ViewFit.FitZoom(new ImagePixelSize(10, 10), new DipSize(10, 10), 0, allowUpscale: false));
    }
}
