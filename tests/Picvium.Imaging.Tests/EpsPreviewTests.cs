using System.Buffers.Binary;
using System.Security.Cryptography;
using Picvium.Core.Imaging;
using Picvium.Imaging.Vector;

namespace Picvium.Imaging.Tests;

public sealed class EpsPreviewTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-eps-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Changed(Action<byte[]> change)
    {
        var data = File.ReadAllBytes(TestImages.FixturePath("eps-tiff.eps"));
        change(data);
        var path = Path.Combine(_folder, Guid.NewGuid() + ".eps");
        File.WriteAllBytes(path, data);
        return path;
    }

    [Theory]
    [InlineData("eps-tiff.eps")]
    [InlineData("eps-wmf.eps")]
    public void IndependentPreviewIsShownWithHonestMetadataAndSourceUnchanged(string name)
    {
        if (name == "eps-wmf.eps" && !ImageFormats.Get(ImageFileFormat.Wmf).IsAvailable) return;
        var path = TestImages.FixturePath(name);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.EpsPreview, decoded.Format);
        Assert.True(decoded.SourceInfo.IsPreview);
        Assert.Null(decoded.SourceInfo.BitsPerPixel);
        Assert.Null(decoded.SourceInfo.CapturedAt);
        Assert.Null(decoded.SourceInfo.Metadata);
        Assert.Equal(new ImagePixelSize(64, 48), decoded.Size); // Preview dimensions, not BoundingBox 640x480.
        Assert.Equal(1, decoded.PageCount); // TIFF preview's extra pages are not EPS pages.
        TestImages.AssertQuadrants(decoded, 0);
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 16, CancellationToken.None);
        Assert.True(thumbnail.SourceInfo.IsPreview);
        Assert.Equal(new ImagePixelSize(16, 12), thumbnail.Size);
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void PreviewOrientationIsAppliedOnceAndExportUsesPreviewPixels()
    {
        var path = TestImages.FixturePath("eps-orientation.eps");
        using var preview = ImageDecoder.Decode(path, CancellationToken.None);
        using var originalTiff = ImageDecoder.Decode(TestImages.FixturePath("orient-6.tif"), CancellationToken.None);
        Assert.Equal(originalTiff.Size, preview.Size);
        Assert.Equal(TestImages.CopyOut(originalTiff), TestImages.CopyOut(preview));
        var output = Path.Combine(_folder, "preview.png");
        ImageEncoder.Save(path, null, [], output, ImageEncoder.ForExtension("png")!, 0, CancellationToken.None);
        using var saved = ImageDecoder.Decode(output, CancellationToken.None);
        Assert.False(saved.SourceInfo.IsPreview);
        Assert.Equal(preview.Size, saved.Size);
        Assert.Equal(TestImages.CopyOut(preview), TestImages.CopyOut(saved));
    }

    [Theory]
    [InlineData(4, 0u)] // missing PS
    [InlineData(4, 29u)] // overlaps header
    [InlineData(8, uint.MaxValue)]
    [InlineData(20, 30u)] // overlaps PostScript
    [InlineData(20, uint.MaxValue)]
    [InlineData(24, uint.MaxValue)]
    public void InvalidRangesAreRejectedBeforeNativeDecode(int position, uint value)
    {
        var path = Changed(b => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(position), value));
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
    }

    [Fact]
    public void MissingPreviewAndConflictingOrMismatchedPayloadsAreNotRendered()
    {
        var missing = Changed(b => b.AsSpan(20, 8).Clear());
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(missing, CancellationToken.None)).Failure);
        var both = Changed(b => b.AsSpan(20, 8).CopyTo(b.AsSpan(12, 8)));
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(both, CancellationToken.None)).Failure);
        var wrong = Changed(b => "%!PS"u8.CopyTo(b.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(20)))));
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(wrong, CancellationToken.None)).Failure);
        var badPs = Changed(b => b[30] = 0);
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(badPs, CancellationToken.None)).Failure);
        Assert.Null(ImageFormats.Detect("%!PS-Adobe-3.0 EPSF-3.0\n"u8, ".eps"));
    }

    [Fact]
    public void LimitsCancellationAndEnginePolicyRemainInForce()
    {
        var path = TestImages.FixturePath("eps-tiff.eps");
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            ImageDecoder.Decode(path, CancellationToken.None, new ImageDecodeLimits(32, 1000))).Failure);
        Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.Decode(path, new CancellationToken(true)));
        Assert.DoesNotContain("PS", EngineSecurityPolicy.AllowedCoders);
        Assert.DoesNotContain("EPS", EngineSecurityPolicy.AllowedCoders);
        Assert.Equal(ImageFileFormat.EpsPreview, ImageFormats.Detect(File.ReadAllBytes(path), ".jpg"));
    }

    [Fact]
    public void OversizedInputAndPreviewAreRejectedBeforeAllocation()
    {
        var path = Path.Combine(_folder, "large.eps");
        var bytes = File.ReadAllBytes(TestImages.FixturePath("eps-tiff.eps"));
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), EpsPreviewDecoder.MaxPreviewBytes + 1);
        using (var stream = File.Create(path))
        {
            stream.Write(bytes);
            stream.SetLength(offset + EpsPreviewDecoder.MaxPreviewBytes + 1L);
        }
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
        using (var stream = File.OpenWrite(path)) stream.SetLength(EpsPreviewDecoder.MaxFileBytes + 1);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
    }
}
