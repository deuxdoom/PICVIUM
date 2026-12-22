using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// Production decoding API (T1-01). Fixtures are generated per test in a temporary folder; format coverage is in
// IndependentFixtureTests and FormatDecodeTests (T1-FMT-B1).
public sealed class ImageDecoderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-decoder-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void PngWithAlphaCopiesStraightBgraIntoPaddedRows()
    {
        byte[] rgba =
        [
            255, 0, 0, 255,    0, 255, 0, 128,   0, 0, 255, 0,
            10, 20, 30, 255,   200, 100, 50, 64,  255, 255, 255, 255,
        ];
        var path = Write("alpha.png", TestImages.FromPixels(rgba, 3, 2, StorageType.Char, PixelMapping.RGBA), MagickFormat.Png);

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Png, decoded.Format);
        Assert.Equal(new ImagePixelSize(3, 2), decoded.Size);
        Assert.True(decoded.HasAlpha);

        const int rowBytes = 3 * 4 + 8;
        var buffer = TestImages.CopyOut(decoded, rowBytes, padding: 0xEE);
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 3; x++)
            {
                var source = (y * 3 + x) * 4;
                var target = y * rowBytes + x * 4;
                // RGBA source -> BGRA target, alpha not premultiplied.
                Assert.Equal(rgba[source + 2], buffer[target]);
                Assert.Equal(rgba[source + 1], buffer[target + 1]);
                Assert.Equal(rgba[source], buffer[target + 2]);
                Assert.Equal(rgba[source + 3], buffer[target + 3]);
            }
            Assert.All(buffer[(y * rowBytes + 12)..((y + 1) * rowBytes)], b => Assert.Equal(0xEE, b));
        }
    }

    [Fact]
    public void JpegIsOpaqueWithFullAlpha()
    {
        using var source = TestImages.Solid(0x33, 0x66, 0xCC, 16, 8);
        var path = Write("solid.jpg", source, MagickFormat.Jpeg);

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Jpeg, decoded.Format);
        Assert.Equal(new ImagePixelSize(16, 8), decoded.Size);
        Assert.False(decoded.HasAlpha);
        var buffer = TestImages.CopyOut(decoded, 16 * 4, padding: 0);
        for (var i = 0; i < buffer.Length; i += 4)
        {
            Assert.InRange(buffer[i], 0xCC - 3, 0xCC + 3);
            Assert.InRange(buffer[i + 1], 0x66 - 3, 0x66 + 3);
            Assert.InRange(buffer[i + 2], 0x33 - 3, 0x33 + 3);
            Assert.Equal(255, buffer[i + 3]);
        }
    }

    [Fact]
    public void FormatComesFromSignatureNotExtension()
    {
        using var source = TestImages.Solid(255, 0, 0, 4, 4);
        var path = Write("really-a-png.jpg", source, MagickFormat.Png);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Png, decoded.Format);
    }

    [Fact]
    public void SixteenBitPngIsScaledToEightBit()
    {
        // Not multiples of 257, so the encoder cannot store them losslessly in 8 bits.
        ushort[] values = [65535, 0, 32768, 1000, 65535, 0];
        var bytes = MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
        using var source = TestImages.FromPixels(bytes, 2, 1, StorageType.Short, PixelMapping.RGB);
        source.Depth = 16;
        var path = Write("deep.png", source, MagickFormat.Png);
        using (var check = new MagickImage(path))
            Assert.Equal(16U, check.Depth);

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(16U, decoded.SourceInfo.ChannelDepth);
        Assert.Equal(48, decoded.SourceInfo.BitsPerPixel);
        var buffer = TestImages.CopyOut(decoded, 2 * 4, padding: 0);
        // 32768/257 = 127.5 -> 128, 1000/257 = 3.9 -> 4.
        Assert.Equal([128, 0, 255, 255, 0, 255, 4, 255], buffer);
    }

    [Fact]
    public void GrayscalePngExportsEqualChannels()
    {
        byte[] gray = [0, 0, 0, 90, 90, 90, 200, 200, 200];
        using var source = TestImages.FromPixels(gray, 3, 1, StorageType.Char, PixelMapping.RGB);
        source.ColorType = ColorType.Grayscale;
        var path = Write("gray.png", source, MagickFormat.Png);

        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal([0, 0, 0, 255, 90, 90, 90, 255, 200, 200, 200, 255], TestImages.CopyOut(decoded, 3 * 4, padding: 0));
    }

    [Fact]
    public void UnsupportedAndEmptyFilesAreRejected()
    {
        var pdfPath = Path.Combine(_folder, "document.pdf");
        File.WriteAllBytes(pdfPath, Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n%%EOF\n"));
        var emptyPath = Path.Combine(_folder, "empty.png");
        File.WriteAllBytes(emptyPath, []);

        Assert.Equal(ImageFormats.Get(ImageFileFormat.Pdf).IsAvailable ? ImageDecodeFailure.Corrupt : ImageDecodeFailure.UnsupportedFormat,
            Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(pdfPath, CancellationToken.None)).Failure);
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat,
            Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(emptyPath, CancellationToken.None)).Failure);
    }

    [Fact]
    public void TruncatedPngIsReportedAsCorrupt()
    {
        using var source = TestImages.Solid(0, 128, 0, 64, 48);
        var full = source.ToByteArray(MagickFormat.Png);
        var path = Path.Combine(_folder, "truncated.png");
        File.WriteAllBytes(path, full[..40]);

        var error = Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None));
        Assert.Equal(ImageDecodeFailure.Corrupt, error.Failure);
    }

    [Fact]
    public void LimitsRejectLargeImagesBeforeDecoding()
    {
        using var source = TestImages.Solid(0, 128, 0, 64, 48);
        var path = Write("large.png", source, MagickFormat.Png);

        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            ImageDecoder.Decode(path, CancellationToken.None, new ImageDecodeLimits(32, long.MaxValue))).Failure);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() =>
            ImageDecoder.Decode(path, CancellationToken.None, new ImageDecodeLimits(1000, 64 * 48 - 1))).Failure);
        using var accepted = ImageDecoder.Decode(path, CancellationToken.None, new ImageDecodeLimits(64, 64 * 48));
        Assert.Equal(new ImagePixelSize(64, 48), accepted.Size);
    }

    [Fact]
    public async Task CancelledRequestDoesNotDecode()
    {
        using var source = TestImages.Solid(0, 128, 0, 8, 8);
        var path = Write("cancel.png", source, MagickFormat.Png);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageDecoder.DecodeAsync(path, cancelled.Token));
    }

    [Fact]
    public void CancelledCopyStopsBeforeWriting()
    {
        using var source = TestImages.Solid(0, 128, 0, 8, 8);
        using var decoded = ImageDecoder.Decode(Write("copy-cancel.png", source, MagickFormat.Png), CancellationToken.None);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var buffer = new byte[8 * 8 * 4];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            Assert.ThrowsAny<OperationCanceledException>(() =>
                decoded.CopyBgraTo(handle.AddrOfPinnedObject(), 8 * 4, cancelled.Token));
        }
        finally
        {
            handle.Free();
        }
        Assert.All(buffer, b => Assert.Equal(0, b));
    }

    [Fact]
    public void DecodingLeavesSourceFileUnchanged()
    {
        using var source = TestImages.Solid(255, 165, 0, 32, 32);
        var path = Write("keep.png", source, MagickFormat.Png);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var writeTime = File.GetLastWriteTimeUtc(path);

        using (ImageDecoder.Decode(path, CancellationToken.None)) { }

        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Equal(writeTime, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void DisposedImageCannotBeCopied()
    {
        using var source = TestImages.Solid(0, 128, 0, 2, 2);
        var decoded = ImageDecoder.Decode(Write("disposed.png", source, MagickFormat.Png), CancellationToken.None);
        decoded.Dispose();
        Assert.Throws<ObjectDisposedException>(() => decoded.CopyBgraTo(1, 8, CancellationToken.None));
    }

    private string Write(string name, MagickImage image, MagickFormat format)
    {
        var path = Path.Combine(_folder, name);
        image.Write(path, format);
        return path;
    }
}
