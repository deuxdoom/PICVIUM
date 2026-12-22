using System.Text;
using ImageMagick;

namespace Picvium.Imaging.Tests;

// T-ICON-01: theme icons are drawn at the device pixel size through the viewer's SVG validation.
public sealed class IconRasterizerTests
{
    private static byte[] Svg(string body) => Encoding.UTF8.GetBytes(
        $$"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 20 20">{{body}}</svg>""");

    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(40)]
    public void SvgIsDrawnSharplyAtTheRequestedPixelSize(int pixels)
    {
        using var icon = IconRasterizer.Render(Svg("""<rect x="0" y="0" width="10" height="20" fill="#FF0000"/>"""), IconFileKind.Svg, pixels, CancellationToken.None);
        Assert.Equal(new Picvium.Core.Imaging.ImagePixelSize(pixels, pixels), icon.Size);
        var bgra = TestImages.CopyOut(icon);
        Assert.Equal([0, 0, 255, 255], bgra.AsSpan(0, 4).ToArray()); // left half red, opaque
        Assert.Equal(0, bgra[(pixels - 1) * 4 + 3]); // right half transparent
    }

    [Fact]
    public void PngIsReducedToFitAndKeepsItsAspect()
    {
        using var source = TestImages.Solid(0, 128, 255, 120, 60);
        var png = source.ToByteArray(MagickFormat.Png);
        using var icon = IconRasterizer.Render(png, IconFileKind.Png, 40, CancellationToken.None);
        Assert.Equal(new Picvium.Core.Imaging.ImagePixelSize(40, 20), icon.Size);
        using var small = IconRasterizer.Render(TestImages.Solid(1, 2, 3, 16, 16).ToByteArray(MagickFormat.Png), IconFileKind.Png, 40, CancellationToken.None);
        Assert.Equal(new Picvium.Core.Imaging.ImagePixelSize(16, 16), small.Size); // never enlarged here; the toolbar scales it
    }

    [Fact]
    public void UnsafeWrongOrOversizedIconsAreRejected()
    {
        Assert.Equal(ImageDecodeFailure.Blocked, Assert.Throws<ImageDecodeException>(
            () => IconRasterizer.Render(Svg("""<script>alert(1)</script>"""), IconFileKind.Svg, 20, CancellationToken.None)).Failure);
        Assert.Equal(ImageDecodeFailure.Blocked, Assert.Throws<ImageDecodeException>(
            () => IconRasterizer.Render(Svg("""<image href="file:///C:/Windows/win.ini" width="20" height="20"/>"""), IconFileKind.Svg, 20, CancellationToken.None)).Failure);
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat, Assert.Throws<ImageDecodeException>(
            () => IconRasterizer.Render(Svg(""), IconFileKind.Png, 20, CancellationToken.None)).Failure);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(
            () => IconRasterizer.Render(new byte[IconRasterizer.MaxBytes + 1], IconFileKind.Png, 20, CancellationToken.None)).Failure);
        using var huge = TestImages.Solid(9, 9, 9, 2000, 10);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(
            () => IconRasterizer.Render(huge.ToByteArray(MagickFormat.Png), IconFileKind.Png, 20, CancellationToken.None)).Failure);
        Assert.Throws<ArgumentOutOfRangeException>(() => IconRasterizer.Render(Svg(""), IconFileKind.Svg, 4, CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => IconRasterizer.Render(Svg(""), IconFileKind.Svg, 20, cancelled.Token));
    }
}
