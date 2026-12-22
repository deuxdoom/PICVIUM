using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// T1-04: EXIF/TIFF orientation is applied once at decode time. The fixtures store the same 64x48 quadrant pixels
// (red, green / blue, white) and differ only in the orientation tag; the expected layouts follow the EXIF
// specification and match Pillow's ImageOps.exif_transpose (checked when the fixtures were generated).
public sealed class OrientationTests
{
    [Theory]
    [InlineData("orient-1.jpg", 1, 64, 48, "RGBW")]
    [InlineData("orient-2.jpg", 2, 64, 48, "GRWB")]
    [InlineData("orient-3.jpg", 3, 64, 48, "WBGR")]
    [InlineData("orient-4.jpg", 4, 64, 48, "BWRG")]
    [InlineData("orient-5.jpg", 5, 48, 64, "RBGW")]
    [InlineData("orient-6.jpg", 6, 48, 64, "BRWG")]
    [InlineData("orient-7.jpg", 7, 48, 64, "WGBR")]
    [InlineData("orient-8.jpg", 8, 48, 64, "GWRB")]
    [InlineData("orient-6.tif", 6, 48, 64, "BRWG")]
    public void OrientationIsAppliedOnceAndReported(string file, int orientation, int width, int height, string corners)
    {
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath(file), CancellationToken.None);
        Assert.Equal(new ImagePixelSize(width, height), decoded.Size);
        Assert.Equal(orientation, decoded.SourceOrientation);
        var bgra = TestImages.CopyOut(decoded);
        (int X, int Y)[] points = [(width / 4, height / 6), (width * 3 / 4, height / 6),
            (width / 4, height * 5 / 6), (width * 3 / 4, height * 5 / 6)];
        for (var i = 0; i < 4; i++)
        {
            var expected = corners[i] switch
            {
                'R' => new byte[] { 255, 0, 0 },
                'G' => [0, 255, 0],
                'B' => [0, 0, 255],
                _ => [255, 255, 255],
            };
            var actual = TestImages.Rgba(bgra, width, points[i].X, points[i].Y);
            for (var c = 0; c < 3; c++)
                Assert.True(Math.Abs(actual[c] - expected[c]) <= 24, $"{file} corner {i}: {string.Join(",", actual)}");
        }
    }

    [Fact]
    public void ImagesWithoutOrientationReportOne()
    {
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath("pillow.bmp"), CancellationToken.None);
        Assert.Equal(1, decoded.SourceOrientation);
    }
}
