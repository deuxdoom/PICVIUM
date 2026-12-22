using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// T1-FMT-B1 formats through the production decoder. Independent fixtures (Fixtures/, written by Pillow, by hand or
// by Windows WIC, see FixtureGenerator/) are the support evidence; engine round trips only cover what no
// independent encoder here can write (JPEG XL, layered PSD) and layout cases.
public sealed class FormatDecodeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-formats-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("pillow.bmp", ImageFileFormat.Bmp, 64, 48, 0)]
    [InlineData("pillow.dib", ImageFileFormat.Bmp, 64, 48, 0)]
    [InlineData("hand-rle8.rle", ImageFileFormat.Bmp, 64, 48, 0)]
    [InlineData("pillow.gif", ImageFileFormat.Gif, 64, 48, 0)]
    [InlineData("pillow-anim.gif", ImageFileFormat.Gif, 64, 48, 0)]
    [InlineData("pillow-3page.tif", ImageFileFormat.Tiff, 64, 48, 0)]
    [InlineData("pillow-lossless.webp", ImageFileFormat.WebP, 64, 48, 0)]
    [InlineData("pillow-anim.webp", ImageFileFormat.WebP, 64, 48, 0)]
    [InlineData("pillow.avif", ImageFileFormat.Avif, 64, 48, 24)]
    [InlineData("wic.heic", ImageFileFormat.Heic, 64, 48, 24)]
    [InlineData("wic.hif", ImageFileFormat.Heic, 64, 48, 24)]
    [InlineData("pillow.jp2", ImageFileFormat.Jpeg2000, 64, 48, 0)]
    [InlineData("pillow.j2k", ImageFileFormat.Jpeg2000Codestream, 64, 48, 0)]
    [InlineData("pillow.pcx", ImageFileFormat.Pcx, 64, 48, 0)]
    [InlineData("hand.dcx", ImageFileFormat.Dcx, 64, 48, 0)]
    [InlineData("hand.tga", ImageFileFormat.Tga, 64, 48, 0)]
    [InlineData("pillow-rle.tga", ImageFileFormat.Tga, 64, 48, 0)]
    [InlineData("hand.psd", ImageFileFormat.Psd, 64, 48, 0)]
    [InlineData("hand.psb", ImageFileFormat.Psb, 64, 48, 0)]
    [InlineData("hand.pict", ImageFileFormat.Pict, 32, 24, 0)]
    [InlineData("hand-3size.ico", ImageFileFormat.Ico, 48, 48, 0)]
    [InlineData("pillow-png.ico", ImageFileFormat.Ico, 256, 256, 0)]
    [InlineData("hand.cur", ImageFileFormat.Cur, 32, 32, 0)]
    public void IndependentFixtureDecodesToTheQuadrantPattern(string file, ImageFileFormat format, int width, int height,
        int tolerance)
    {
        var path = TestImages.FixturePath(file);
        var before = SHA256.HashData(File.ReadAllBytes(path));

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(format, decoded.Format);
        Assert.Equal(new ImagePixelSize(width, height), decoded.Size);
        TestImages.AssertQuadrants(decoded, tolerance, file);
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void WbmpDecodesOneBitPixels()
    {
        using var decoded = ImageDecoder.Decode(TestImages.FixturePath("hand.wbmp"), CancellationToken.None);
        Assert.Equal(ImageFileFormat.Wbmp, decoded.Format);
        Assert.Equal(new ImagePixelSize(64, 48), decoded.Size);
        var bgra = TestImages.CopyOut(decoded);
        // Top-left and bottom-right quadrants are white (bit 1), the others black.
        Assert.Equal([255, 255, 255, 255], TestImages.Rgba(bgra, 64, 16, 8));
        Assert.Equal([0, 0, 0, 255], TestImages.Rgba(bgra, 64, 48, 8));
        Assert.Equal([0, 0, 0, 255], TestImages.Rgba(bgra, 64, 16, 40));
        Assert.Equal([255, 255, 255, 255], TestImages.Rgba(bgra, 64, 48, 40));
    }

    [Fact]
    public void HintOnlyFormatWithAnotherExtensionIsUnsupported()
    {
        var path = Path.Combine(_folder, "targa.bin");
        File.Copy(TestImages.FixturePath("hand.tga"), path);
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat,
            Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
    }

    [Fact]
    public void SignatureWinsOverAMisleadingExtension()
    {
        var path = Path.Combine(_folder, "really-a-psd.tga");
        File.Copy(TestImages.FixturePath("hand.psd"), path);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Psd, decoded.Format);
    }

    [Fact]
    public void JpegXlRoundTrip()
    {
        // No independent JPEG XL encoder on this machine: engine round trip only (FORMAT_SUPPORT_SCOPE.md).
        using var source = TestImages.Quadrants(64, 48);
        source.Quality = 100;
        var path = Write("engine.jxl", source, MagickFormat.Jxl);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.JpegXl, decoded.Format);
        TestImages.AssertQuadrants(decoded, 8);
    }

    [Theory]
    [InlineData(MagickFormat.Psd, ImageFileFormat.Psd)]
    [InlineData(MagickFormat.Psb, ImageFileFormat.Psb)]
    public void LayeredPhotoshopFileShowsTheComposite(MagickFormat engineFormat, ImageFileFormat expected)
    {
        // The engine writes the first image as the merged composite and the rest as layers.
        using var layers = new MagickImageCollection
        {
            TestImages.Quadrants(64, 48),
            TestImages.Solid(255, 0, 255, 64, 48),
            TestImages.Solid(0, 0, 0, 32, 24),
        };
        var path = Path.Combine(_folder, "layers." + engineFormat.ToString().ToLowerInvariant());
        layers.Write(path, engineFormat);
        using (var check = new MagickImageCollection(path))
            Assert.True(check.Count >= 3, $"expected composite + 2 layers, got {check.Count} images");

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(expected, decoded.Format);
        Assert.Equal(new ImagePixelSize(64, 48), decoded.Size);
        TestImages.AssertQuadrants(decoded, 0);
    }

    [Fact]
    public void IconShowsTheLargestEntryWhateverItsPosition()
    {
        using var icon = new MagickImageCollection
        {
            TestImages.Solid(255, 0, 255, 16, 16),
            TestImages.Quadrants(48, 48),
            TestImages.Solid(0, 0, 0, 32, 32),
        };
        var path = Path.Combine(_folder, "engine.ico");
        icon.Write(path, MagickFormat.Ico);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(48, 48), decoded.Size);
        TestImages.AssertQuadrants(decoded, 0);
    }

    [Fact]
    public void FirstGifFrameIsPlacedOnItsLogicalScreen()
    {
        // Frame 1 covers 8x6 at +4+6 of a 20x16 screen; frame 2 covers the whole screen.
        using var frames = new MagickImageCollection();
        var first = TestImages.Solid(0, 255, 0, 8, 6);
        first.Page = new MagickGeometry(4, 6, 20, 16);
        first.AnimationDelay = 10;
        frames.Add(first);
        var second = TestImages.Solid(0, 0, 255, 20, 16);
        second.Page = new MagickGeometry(0, 0, 20, 16);
        second.AnimationDelay = 10;
        frames.Add(second);
        var path = Path.Combine(_folder, "offset.gif");
        frames.Write(path, MagickFormat.Gif);

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(20, 16), decoded.Size);
        var bgra = TestImages.CopyOut(decoded);
        Assert.Equal([0, 255, 0, 255], TestImages.Rgba(bgra, 20, 4, 6));
        Assert.Equal([0, 255, 0, 255], TestImages.Rgba(bgra, 20, 11, 11));
        Assert.Equal(0, TestImages.Rgba(bgra, 20, 0, 0)[3]);
        Assert.Equal(0, TestImages.Rgba(bgra, 20, 12, 6)[3]);
        Assert.Equal(0, TestImages.Rgba(bgra, 20, 19, 15)[3]);
    }

    [Fact]
    public void FirstPageOfAMultiPageFileIsShown()
    {
        // Independent multi-page fixtures: page 1 is the quadrant pattern, later pages are solid colours.
        foreach (var file in new[] { "pillow-3page.tif", "hand.dcx", "pillow-anim.gif", "pillow-anim.webp" })
        {
            using var all = new MagickImageCollection(TestImages.FixturePath(file));
            Assert.True(all.Count >= 2, $"{file}: {all.Count} frames");
            using var decoded = ImageDecoder.Decode(TestImages.FixturePath(file), CancellationToken.None);
            TestImages.AssertQuadrants(decoded, 0, file);
        }
    }

    private string Write(string name, MagickImage image, MagickFormat format)
    {
        var path = Path.Combine(_folder, name);
        image.Write(path, format);
        return path;
    }
}
