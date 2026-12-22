using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// T4-01 Save As: real encoding of the target format, edits re-applied at full precision, orientation reset,
// source untouched, atomic replace.
public sealed class ImageEncoderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-encoder-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("JPEG", ImageFileFormat.Jpeg, 24)]
    [InlineData("PNG", ImageFileFormat.Png, 0)]
    [InlineData("BMP", ImageFileFormat.Bmp, 0)]
    [InlineData("TIFF", ImageFileFormat.Tiff, 0)]
    [InlineData("WebP", ImageFileFormat.WebP, 24)]
    [InlineData("AVIF", ImageFileFormat.Avif, 24)]
    [InlineData("GIF", ImageFileFormat.Gif, 0)]
    public void EachFormatIsReallyEncodedWithTheEditsApplied(string name, ImageFileFormat detected, int tolerance)
    {
        var source = Copy("pillow.bmp", "source.bmp"); // 64x48 red|green / blue|white
        var before = SHA256.HashData(File.ReadAllBytes(source));
        var format = ImageEncoder.Formats.Single(f => f.Name == name);
        var target = Path.Combine(_folder, "saved." + format.Extension);

        ImageEncoder.Save(source, null, [ImageEdit.RotateRight], target, format, format.DefaultQuality, CancellationToken.None);

        using var saved = ImageDecoder.Decode(target, CancellationToken.None);
        Assert.Equal(detected, saved.Format); // the bytes are the target format, not a renamed file
        Assert.Equal(new ImagePixelSize(48, 64), saved.Size);
        AssertCorners(saved, "BRWG", tolerance); // rotated right: blue|red / white|green
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(source)));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void OrientationIsAppliedOnceAndWrittenAsNormal()
    {
        var source = Copy("orient-6.jpg", "portrait.jpg"); // stored 64x48 with EXIF orientation 6
        var target = Path.Combine(_folder, "upright.jpg");
        ImageEncoder.Save(source, null, [], target, ImageEncoder.ForExtension(".jpg")!, 95, CancellationToken.None);
        using var saved = ImageDecoder.Decode(target, CancellationToken.None);
        Assert.Equal(1, saved.SourceOrientation);
        Assert.Equal(new ImagePixelSize(48, 64), saved.Size);
        AssertCorners(saved, "BRWG", 24);
        using var raw = new MagickImage(target);
        Assert.Equal((ushort)1, raw.GetExifProfile()?.GetValue(ExifTag.Orientation)?.Value ?? 1);
    }

    [Fact]
    public void CropAndResizeStepsUseTheSourceGeometry()
    {
        var source = Copy("pillow.bmp", "steps.bmp");
        var target = Path.Combine(_folder, "steps.png");
        ImageEdit[] edits = [ImageEdit.Crop(new PixelRect(0, 0, 32, 24)), ImageEdit.Resize(new ImagePixelSize(16, 12))];
        ImageEncoder.Save(source, null, edits, target, ImageEncoder.ForExtension("png")!, 0, CancellationToken.None);
        using var saved = ImageDecoder.Decode(target, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(16, 12), saved.Size);
        AssertCorners(saved, "RRRR", 2); // only the red quadrant was kept
    }

    [Fact]
    public void SixteenBitPngKeepsItsPrecision()
    {
        ushort[] values = [65535, 0, 1000, 33333, 7, 65000];
        var bytes = MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
        using (var deep = TestImages.FromPixels(bytes, 2, 1, StorageType.Short, PixelMapping.RGB))
        {
            deep.Depth = 16;
            deep.Write(Path.Combine(_folder, "deep.png"), MagickFormat.Png);
        }
        var target = Path.Combine(_folder, "deep-copy.png");
        ImageEncoder.Save(Path.Combine(_folder, "deep.png"), null, [], target, ImageEncoder.ForExtension("png")!, 0, CancellationToken.None);
        using var saved = new MagickImage(target);
        Assert.Equal(16U, saved.Depth);
        using var pixels = saved.GetPixels();
        Assert.Equal(values, pixels.ToShortArray(PixelMapping.RGB));
    }

    [Fact]
    public void JpegFillsTransparencyWithWhite()
    {
        byte[] rgba = [255, 0, 0, 255, 0, 0, 255, 0];
        using (var alpha = TestImages.FromPixels(rgba, 2, 1, StorageType.Char, PixelMapping.RGBA))
            alpha.Write(Path.Combine(_folder, "alpha.png"), MagickFormat.Png);
        var target = Path.Combine(_folder, "alpha.jpg");
        ImageEncoder.Save(Path.Combine(_folder, "alpha.png"), null, [], target, ImageEncoder.ForExtension("jpg")!, 100, CancellationToken.None);
        using var saved = ImageDecoder.Decode(target, CancellationToken.None);
        var bgra = TestImages.CopyOut(saved);
        var transparent = TestImages.Rgba(bgra, 2, 1, 0);
        Assert.All(transparent[..3], c => Assert.InRange(c, 230, 255));
    }

    [Fact]
    public void ExistingTargetIsReplacedOnlyWhenEncodingSucceeds()
    {
        var source = Copy("pillow.bmp", "replace.bmp");
        var target = Path.Combine(_folder, "existing.png");
        File.WriteAllText(target, "old content");
        // A crop outside the image fails: the old file stays and no temporary file is left behind.
        Assert.ThrowsAny<Exception>(() => ImageEncoder.Save(source, null, [ImageEdit.Crop(new PixelRect(60, 0, 32, 24))],
            target, ImageEncoder.ForExtension("png")!, 0, CancellationToken.None));
        Assert.Equal("old content", File.ReadAllText(target));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp"));
        ImageEncoder.Save(source, null, [], target, ImageEncoder.ForExtension("png")!, 0, CancellationToken.None);
        using var saved = ImageDecoder.Decode(target, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Png, saved.Format);
    }

    [Theory]
    [InlineData(int.MaxValue, 0, 2, 1)]
    [InlineData(0, int.MaxValue, 1, 2)]
    public void OverflowingCropExtentIsRejectedWithoutChangingSourceOrTarget(int x, int y, int width, int height)
    {
        var source = Copy("pillow.bmp", "overflow-source.bmp");
        var sourceHash = SHA256.HashData(File.ReadAllBytes(source));
        var target = Path.Combine(_folder, "existing.png");
        File.WriteAllText(target, "keep existing file");

        Assert.Throws<ArgumentOutOfRangeException>(() => ImageEncoder.Save(source, null,
            [ImageEdit.Crop(new PixelRect(x, y, width, height))], target,
            ImageEncoder.ForExtension("png")!, 0, CancellationToken.None));

        Assert.Equal("keep existing file", File.ReadAllText(target));
        Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(source)));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp"));
    }

    private string Copy(string fixture, string name)
    {
        var path = Path.Combine(_folder, name);
        File.Copy(TestImages.FixturePath(fixture), path);
        return path;
    }

    private static void AssertCorners(DecodedImage image, string corners, int tolerance)
    {
        var w = image.Size.Width;
        var h = image.Size.Height;
        var bgra = TestImages.CopyOut(image);
        (int X, int Y)[] points = [(w / 4, h / 6), (w * 3 / 4, h / 6), (w / 4, h * 5 / 6), (w * 3 / 4, h * 5 / 6)];
        for (var i = 0; i < 4; i++)
        {
            byte[] expected = corners[i] switch { 'R' => [255, 0, 0], 'G' => [0, 255, 0], 'B' => [0, 0, 255], _ => [255, 255, 255] };
            var actual = TestImages.Rgba(bgra, w, points[i].X, points[i].Y);
            for (var c = 0; c < 3; c++)
                Assert.True(Math.Abs(actual[c] - expected[c]) <= tolerance, $"corner {i}: {string.Join(",", actual)}");
        }
    }
}
