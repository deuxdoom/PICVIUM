using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// T2-02: thumbnails come from the viewer's decode path (orientation once, same frame/page), only smaller.
public sealed class ThumbnailDecodeTests
{
    [Theory]
    [InlineData("orient-6.jpg", 12, 16, "BRWG")]
    [InlineData("orient-6.tif", 12, 16, "BRWG")]
    [InlineData("orient-1.jpg", 16, 12, "RGBW")]
    public void ThumbnailsAreUprightAndFitTheRequestedSide(string file, int width, int height, string corners)
    {
        using var thumbnail = ImageDecoder.DecodeThumbnail(TestImages.FixturePath(file), 16, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(width, height), thumbnail.Size);
        var bgra = TestImages.CopyOut(thumbnail);
        (int X, int Y)[] points = [(width / 4, height / 6), (width * 3 / 4, height / 6), (width / 4, height * 5 / 6), (width * 3 / 4, height * 5 / 6)];
        for (var i = 0; i < 4; i++)
        {
            byte[] expected = corners[i] switch { 'R' => [255, 0, 0], 'G' => [0, 255, 0], 'B' => [0, 0, 255], _ => [255, 255, 255] };
            var actual = TestImages.Rgba(bgra, width, points[i].X, points[i].Y);
            for (var c = 0; c < 3; c++) Assert.True(Math.Abs(actual[c] - expected[c]) <= 48, $"{file} corner {i}: {string.Join(",", actual)}");
        }
    }

    [Fact]
    public void SmallImagesAreNotEnlargedAndPagesAndIconsFollowTheViewer()
    {
        using var jpeg = ImageDecoder.DecodeThumbnail(TestImages.FixturePath("orient-6.jpg"), 160, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(48, 64), jpeg.Size); // no DCT up-scaling of a small JPEG
        using var small = ImageDecoder.DecodeThumbnail(TestImages.FixturePath("pillow.bmp"), 160, CancellationToken.None);
        using var full = ImageDecoder.Decode(TestImages.FixturePath("pillow.bmp"), CancellationToken.None);
        Assert.Equal(full.Size, small.Size);
        using var icon = ImageDecoder.DecodeThumbnail(TestImages.FixturePath("hand-3size.ico"), 160, CancellationToken.None);
        using var iconFull = ImageDecoder.Decode(TestImages.FixturePath("hand-3size.ico"), CancellationToken.None);
        Assert.Equal((iconFull.Page, iconFull.Size), (icon.Page, icon.Size)); // the largest entry, as shown
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageDecoder.DecodeThumbnail(TestImages.FixturePath("pillow.bmp"), 4, CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.DecodeThumbnail(TestImages.FixturePath("orient-1.jpg"), 16, cancelled.Token));
    }

    [Fact]
    public void LargeJpegIsDecodedAtReducedScale()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Picvium.slnx"))) root = root.Parent;
        var path = Path.Combine(root!.FullName, "SAMPLE", "SAMPLE_01.jpg"); // 4912 x 3264, read only
        var hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 160, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(160, 106), thumbnail.Size);
        Assert.Equal(hash, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
    }
}
