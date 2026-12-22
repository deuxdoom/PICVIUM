using System.Security.Cryptography;
using Picvium.Core.Imaging;
using Picvium.Imaging.Vector;

namespace Picvium.Imaging.Tests;

public sealed class PdfDecodeTests
{
    [Fact]
    public void DisplayTargetRendersPagesAtScreenResolutionWithoutChangingExportOrRasterImages()
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var path = TestImages.FixturePath("pdf-pages.pdf");
        using var landscape = ImageDecoder.Decode(path, CancellationToken.None, pdfRenderSize: 600);
        Assert.Equal(new ImagePixelSize(600, 450), landscape.Size);
        Assert.Equal(new PdfPageSize(48, 36), landscape.PdfPageSize);
        TestImages.AssertQuadrants(landscape, 0);
        using var portrait = ImageDecoder.Decode(path, CancellationToken.None, page: 1, pdfRenderSize: 600);
        Assert.Equal(new ImagePixelSize(450, 600), portrait.Size);
        Assert.Equal(new PdfPageSize(36, 48), portrait.PdfPageSize);
        Assert.Equal(1, portrait.Page);
        using var standard = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(64, 48), standard.Size);
        Assert.Equal(landscape.PdfPageSize, standard.PdfPageSize);
        using var raster = ImageDecoder.Decode(TestImages.FixturePath("pillow.bmp"), CancellationToken.None, pdfRenderSize: 600);
        Assert.Equal(new ImagePixelSize(64, 48), raster.Size);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageDecoder.Decode(path, CancellationToken.None, pdfRenderSize: 0));
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            ImageDecoder.Decode(path, CancellationToken.None, new ImageDecodeLimits(500, 1_000_000), pdfRenderSize: 600)).Failure);
        Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.Decode(path, new CancellationToken(true), pdfRenderSize: 600));
    }

    [Theory]
    [InlineData(0, 600, 450)]
    [InlineData(1, 450, 600)]
    [InlineData(2, 600, 450)]
    public void VisibleRegionMatchesFullPageIncludingRotationAndCropBox(int page, int width, int height)
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var path = TestImages.FixturePath("pdf-pages.pdf");
        using var full = ImageDecoder.Decode(path, CancellationToken.None, page: page, pdfRenderSize: 600);
        var region = new PdfRenderRegion(width, height, 120, 100, 240, 220);
        using var detail = ImageDecoder.DecodePdfRegion(path, page, region, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(240, 220), detail.Size);
        Assert.Equal(full.PdfPageSize, detail.PdfPageSize);
        var expected = TestImages.CopyOut(full);
        var actual = TestImages.CopyOut(detail);
        for (var y = 0; y < region.Height; y++)
            Assert.Equal(expected.AsSpan(((y + region.Y) * width + region.X) * 4, region.Width * 4).ToArray(),
                actual.AsSpan(y * region.Width * 4, region.Width * 4).ToArray());
    }

    [Fact]
    public void LongPageDetailIsSharpAtRequestedZoomWithoutAllocatingTheWholePage()
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var path = TestImages.FixturePath("pdf-long.pdf");
        using var preview = ImageDecoder.Decode(path, CancellationToken.None, pdfRenderSize: 4096);
        Assert.Equal(new PdfPageSize(300, 6000), preview.PdfPageSize);
        Assert.Equal(new ImagePixelSize(205, 4096), preview.Size);
        // 150% at 96 DPI: a 600 × 12000 page, but only a 600 × 260 viewport allocation.
        using var detail = ImageDecoder.DecodePdfRegion(path, 0, new(600, 12000, 0, 120, 600, 260), CancellationToken.None);
        Assert.Equal(new ImagePixelSize(600, 260), detail.Size);
        var pixels = TestImages.CopyOut(detail);
        Assert.Contains(Enumerable.Range(0, 600 * 260).Select(i => pixels[i * 4]), v => v < 30);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageDecoder.DecodePdfRegion(path, 0, new(600, 12000, 0, 0, 601, 100), CancellationToken.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageDecoder.DecodePdfRegion(path, 0, new(6000, 12000, 0, 0, 5000, 100), CancellationToken.None));
        Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.DecodePdfRegion(path, 0, new(600, 12000, 0, 0, 600, 200), new(true)));
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat, Assert.Throws<ImageDecodeException>(() =>
            ImageDecoder.DecodePdfRegion(TestImages.FixturePath("pillow.bmp"), 0, new(64, 48, 0, 0, 32, 24), CancellationToken.None)).Failure);
    }

    [Fact]
    public void VerifiedWindowsX64NativeIsPresent()
    {
        if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64)
            Assert.True(ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable);
    }

    [Fact]
    public void PasswordProtectedPdfIsUnsupportedAndFollowingDecodeStillWorks()
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat, Assert.Throws<ImageDecodeException>(() =>
            ImageDecoder.Decode(TestImages.FixturePath("pdf-password.pdf"), CancellationToken.None)).Failure);
        using var valid = ImageDecoder.Decode(TestImages.FixturePath("pdf-pages.pdf"), CancellationToken.None);
        TestImages.AssertQuadrants(valid, 0);
    }

    [Fact]
    public void SavingSelectedPageActuallyEncodesPng()
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var folder = Directory.CreateTempSubdirectory("picvium-pdf-export-");
        try
        {
            var target = Path.Combine(folder.FullName, "page.png");
            ImageEncoder.Save(TestImages.FixturePath("pdf-pages.pdf"), 1, [], target,
                ImageEncoder.ForExtension("png")!, 0, CancellationToken.None);
            Assert.True(File.ReadAllBytes(target).AsSpan().StartsWith(new byte[] { 137, 80, 78, 71 }));
            using var image = ImageDecoder.Decode(target, CancellationToken.None);
            Assert.Equal(new ImagePixelSize(48, 64), image.Size);
            Assert.Equal([0, 0, 255, 255], TestImages.Rgba(TestImages.CopyOut(image), 48, 12, 16));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void SignatureWinsAndGhostscriptStaysBlocked()
    {
        Assert.Equal(ImageFileFormat.Pdf, ImageFormats.Detect("%PDF-1.7\n"u8, ".jpg"));
        Assert.Null(ImageFormats.Detect("not a PDF"u8, ".pdf"));
        Assert.DoesNotContain("PDF", EngineSecurityPolicy.AllowedCoders);
        Assert.DoesNotContain("PS", EngineSecurityPolicy.AllowedCoders);
    }

    [Theory]
    [InlineData("pdf-pages.pdf")]
    [InlineData("pdf-active.pdf")]
    public void IndependentPagesRenderWithoutChangingSource(string name)
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var path = TestImages.FixturePath(name);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        using var image = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Pdf, image.Format);
        Assert.Equal(new ImagePixelSize(64, 48), image.Size);
        Assert.Equal(3, image.PageCount);
        Assert.Equal(0, image.Page);
        Assert.Null(image.SourceInfo.BitsPerPixel);
        TestImages.AssertQuadrants(image, 0);
        using var rotated = ImageDecoder.Decode(path, CancellationToken.None, page: 1);
        Assert.Equal(new ImagePixelSize(48, 64), rotated.Size);
        var pixels = TestImages.CopyOut(rotated);
        Assert.Equal([0, 0, 255, 255], TestImages.Rgba(pixels, 48, 12, 16));
        Assert.Equal([255, 0, 0, 255], TestImages.Rgba(pixels, 48, 36, 16));
        Assert.Equal([255, 255, 255, 255], TestImages.Rgba(pixels, 48, 12, 48));
        Assert.Equal([0, 255, 0, 255], TestImages.Rgba(pixels, 48, 36, 48));
        using var cropped = ImageDecoder.Decode(path, CancellationToken.None, page: 2);
        Assert.Equal(new ImagePixelSize(32, 24), cropped.Size);
        Assert.Equal([255, 0, 0, 255], TestImages.Rgba(TestImages.CopyOut(cropped), 32, 16, 12));
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void ThumbnailLimitsInvalidPageAndCancellation()
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var path = TestImages.FixturePath("pdf-pages.pdf");
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 16, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(16, 12), thumbnail.Size);
        TestImages.AssertQuadrants(thumbnail, 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageDecoder.Decode(path, CancellationToken.None, page: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageDecoder.Decode(path, CancellationToken.None, page: 3));
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            ImageDecoder.Decode(path, CancellationToken.None, new ImageDecodeLimits(32, 1000))).Failure);
        Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.Decode(path, new CancellationToken(true)));
        using var large = new MemoryStream();
        large.SetLength(PdfDecoder.MaxFileBytes + 1);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            PdfDecoder.Decode(large, ImageDecodeLimits.Default, null, null, CancellationToken.None)).Failure);
    }

    [Fact]
    public async Task ConcurrentThumbnailsAndPagesDoNotRaceNativeState()
    {
        if (!ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable) return;
        var path = TestImages.FixturePath("pdf-pages.pdf");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() =>
        {
            using var image = ImageDecoder.Decode(path, CancellationToken.None, page: i % 3);
            Assert.Equal(i % 3, image.Page);
            Assert.Equal(3, image.PageCount);
        })));
    }
}
