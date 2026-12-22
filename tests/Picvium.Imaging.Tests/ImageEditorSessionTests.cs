using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class ImageEditorSessionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-editor-session-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task SixteenBitAdjustmentPreservesPrecisionAlphaAndOriginalWhilePreviewMatchesExport()
    {
        ushort[] rgba = [12345, 30123, 54321, 32767, 23011, 44009, 9001, 65535, 137, 721, 1901, 0];
        var source = Path.Combine(_folder, "original.png");
        using (var image = TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(), 3, 1, StorageType.Short, PixelMapping.RGBA))
        { image.Depth = 16; image.Write(source, MagickFormat.Png); }
        var originalHash = SHA256.HashData(File.ReadAllBytes(source));
        var adjustment = new ColorAdjustments { Hue = 35, Saturation = 20, Gamma = 1.2, Temperature = 10 };
        ImageEdit[] steps = [ImageEdit.AdjustColor(adjustment)];
        var snapshot = "";
        await using (var session = await ImageEditorSession.CreateAsync(source, null, Token))
        {
            snapshot = session.SourcePath;
            var neutral = await session.RenderAsync([], Token);
            var live = await ImageEditorSession.PreviewAdjustmentAsync(neutral, adjustment, Token);
            var committed = await session.RenderAsync(steps, Token);
            Assert.Equal(new ImagePixelSize(3, 1), committed.ImageSize);
            var target = Path.Combine(_folder, "edited.png");
            await session.SaveAsync(steps, target, ImageEncoder.ForExtension("png")!, 0, Token);
            using var saved = new MagickImage(target);
            Assert.Equal(16U, saved.Depth);
            using var pixels = saved.GetPixels();
            var values = pixels.ToShortArray(PixelMapping.RGBA)!;
            Assert.Equal(rgba[3], values[3]); Assert.Equal(rgba[7], values[7]); Assert.Equal(rgba[11], values[11]);
            Assert.Contains(values, value => value % 257 != 0);
            using var decoded = ImageDecoder.Decode(target, Token);
            Assert.Equal(committed.Bgra, TestImages.CopyOut(decoded));
            for (var i = 0; i < live.Bgra.Length; i++) Assert.InRange(Math.Abs(live.Bgra[i] - committed.Bgra[i]), 0, 2);
            Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(source)));
        }
        Assert.False(File.Exists(snapshot));
    }

    [Fact]
    public async Task SnapshotPreventsDoubleApplyingEditsAfterOverwriteAndCancelledSaveLeavesTargetIntact()
    {
        var source = Path.Combine(_folder, "source.bmp"); File.Copy(TestImages.FixturePath("pillow.bmp"), source);
        await using var session = await ImageEditorSession.CreateAsync(source, null, Token);
        ImageEdit[] edits = [ImageEdit.AdjustColor(new() { Brightness = 10 }), ImageEdit.RotateRight, ImageEdit.Resize(new(24, 32))];
        var format = ImageEncoder.ForExtension("bmp")!;
        await session.SaveAsync(edits, source, format, 0, Token);
        var first = File.ReadAllBytes(source);
        await session.SaveAsync(edits, source, format, 0, Token);
        Assert.Equal(first, File.ReadAllBytes(source));
        using var decoded = ImageDecoder.Decode(source, Token); Assert.Equal(new ImagePixelSize(24, 32), decoded.Size);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SaveAsync(edits, source, format, 0, cancelled.Token));
        Assert.Equal(first, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task LargeProxyIsBoundedAndLogicalCropAndResizeDimensionsStayExact()
    {
        var source = Path.Combine(_folder, "large.png");
        using (var image = TestImages.Quadrants(2400, 1800)) image.Write(source, MagickFormat.Png);
        await using var session = await ImageEditorSession.CreateAsync(source, null, Token);
        var preview = await session.RenderAsync([], Token);
        Assert.Equal(new ImagePixelSize(2400, 1800), preview.ImageSize);
        Assert.Equal(new ImagePixelSize(1600, 1200), preview.PixelSize);
        var cropped = await session.RenderAsync([ImageEdit.Crop(new(1200, 900, 1001, 701)), ImageEdit.Resize(new(500, 350))], Token);
        Assert.Equal(new ImagePixelSize(500, 350), cropped.ImageSize);
        Assert.Equal(new ImagePixelSize(500, 350), cropped.PixelSize);
    }

    [Theory]
    [InlineData(ResizeFilter.Lanczos)]
    [InlineData(ResizeFilter.Nearest)]
    [InlineData(ResizeFilter.Bilinear)]
    [InlineData(ResizeFilter.Bicubic)]
    public async Task SelectedResizeFilterMatchesActualPngExportAndRetainsAlpha(ResizeFilter filter)
    {
        var source = Path.Combine(_folder, "rgba.png");
        byte[] rgba = [255,0,0,255, 0,255,0,128, 0,0,255,0, 255,255,255,255];
        using (var input = TestImages.FromPixels(rgba, 2, 2, StorageType.Char, PixelMapping.RGBA)) input.Write(source, MagickFormat.Png);
        var hash = SHA256.HashData(File.ReadAllBytes(source));
        await using var session = await ImageEditorSession.CreateAsync(source, null, Token);
        ImageEdit[] edits = [ImageEdit.Resize(new(13, 11), filter)];
        var frame = await session.RenderAsync(edits, Token);
        var target = Path.Combine(_folder, "out.png"); await session.SaveAsync(edits, target, ImageEncoder.ForExtension("png")!, 0, Token);
        using var saved = ImageDecoder.Decode(target, Token);
        Assert.Equal(new ImagePixelSize(13, 11), saved.Size);
        var encoded = TestImages.CopyOut(saved);
        for (var i = 0; i < encoded.Length; i += 4)
        {
            // Q16 filtered samples round once when this 8-bit PNG is encoded; hidden RGB is undefined at alpha=0.
            Assert.InRange(Math.Abs(frame.Bgra[i + 3] - encoded[i + 3]), 0, 1);
            if (frame.Bgra[i + 3] != 0 && encoded[i + 3] != 0)
                for (var channel = 0; channel < 3; channel++) Assert.InRange(Math.Abs(frame.Bgra[i + channel] - encoded[i + channel]), 0, 1);
        }
        var alpha = frame.Bgra.Where((_, index) => index % 4 == 3).ToArray();
        Assert.Contains((byte)0, alpha); Assert.Contains((byte)255, alpha);
        if (filter == ResizeFilter.Nearest) Assert.All(alpha, a => Assert.Contains(a, new byte[] { 0,128,255 }));
        else Assert.Contains(alpha, a => a is > 0 and < 255 && a != 128);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
    }
}
