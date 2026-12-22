using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class EditorRegionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-region-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Source()
    {
        var rgba = new ushort[48 * 32 * 4];
        for (var y = 0; y < 32; y++) for (var x = 0; x < 48; x++)
        {
            var i = (y * 48 + x) * 4;
            rgba[i] = (ushort)((x + y) % 2 == 0 ? 9001 : 59003);
            rgba[i + 1] = (ushort)(10007 + x * 509); rgba[i + 2] = (ushort)(19001 + y * 701);
            rgba[i + 3] = (ushort)(x % 3 == 0 ? 32767 : 65535);
        }
        var path = Path.Combine(_folder, "source.png");
        using var image = TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(), 48, 32, StorageType.Short, PixelMapping.RGBA);
        image.Depth = 16; image.Write(path, MagickFormat.Png); return path;
    }
    private static ushort[] Read(string path)
    { using var image = new MagickImage(path); using var pixels = image.GetPixels(); return pixels.ToShortArray(PixelMapping.RGBA)!; }
    private static ImageEdit Step(bool mosaic, RegionEffectSettings settings) => mosaic ? ImageEdit.Mosaic(settings) : ImageEdit.RegionBlur(settings);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectedPixelsChangeWhileOutsideAlphaPrecisionDimensionsAndOriginalArePreserved(bool mosaic)
    {
        var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source)); var before = Read(source);
        await using var session = await ImageEditorSession.CreateAsync(source, null, Token);
        var target = Path.Combine(_folder, "result.png");
        await session.SaveAsync([Step(mosaic, new(new(8, 8, 24, 16), 20))], target, ImageEncoder.ForExtension("png")!, 0, Token);
        var after = Read(target);
        for (var y = 0; y < 32; y++) for (var x = 0; x < 48; x++)
        {
            var i = (y * 48 + x) * 4;
            Assert.Equal(before[i + 3], after[i + 3]);
            if (x < 8 || x >= 32 || y < 8 || y >= 24) Assert.Equal(before.AsSpan(i, 4).ToArray(), after.AsSpan(i, 4).ToArray());
        }
        var center = (12 * 48 + 12) * 4;
        Assert.NotEqual(before[center], after[center]);
        if (mosaic) Assert.Equal(after.AsSpan((9 * 48 + 9) * 4, 3).ToArray(), after.AsSpan((10 * 48 + 10) * 4, 3).ToArray());
        else Assert.True(Math.Abs(after[center] - after[center + 4]) < Math.Abs(before[center] - before[center + 4]));
        using var result = new MagickImage(target);
        Assert.Equal(48u, result.Width); Assert.Equal(32u, result.Height); Assert.Equal(16u, result.Depth);
        Assert.Contains(after.Where((_, i) => i % 4 != 3), value => value % 257 != 0);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GeometryThenRegionUsesCurrentCoordinatesAndFullPreviewMatchesSave(bool mosaic)
    {
        await using var session = await ImageEditorSession.CreateAsync(Source(), null, Token);
        var step = Step(mosaic, new(new(6, 4, 12, 8), 20));
        ImageEdit[] steps = [ImageEdit.Resize(new(24, 16)), step];
        var preview = await session.RenderAsync(steps, Token);
        var target = Path.Combine(_folder, "result.png");
        await session.SaveAsync(steps, target, ImageEncoder.ForExtension("png")!, 0, Token);
        using var decoded = ImageDecoder.Decode(target, Token);
        var expected = new byte[24 * 16 * 4];
        var handle = GCHandle.Alloc(expected, GCHandleType.Pinned);
        try { decoded.CopyBgraTo(handle.AddrOfPinnedObject(), 24 * 4, Token); } finally { handle.Free(); }
        Assert.Equal(new ImagePixelSize(24, 16), preview.ImageSize);
        Assert.Equal(expected, preview.Bgra);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReducedProxyMapsBothAxesPreservesOutsideAndAlphaAndRejectsInvalidBounds(bool mosaic)
    {
        await using var session = await ImageEditorSession.CreateAsync(Source(), null, Token);
        var rendered = await session.RenderAsync([], Token);
        // Rounded proxy dimensions need independent axis scales (48/101 and 32/69).
        var basis = rendered with { ImageSize = new(101, 69) };
        var before = basis.Bgra.ToArray();
        var preview = await ImageEditorSession.PreviewEditAsync(basis, Step(mosaic, new(new(22, 17, 42, 31), 20)), Token);
        Assert.Equal(basis.ImageSize, preview.ImageSize); Assert.Equal(basis.PixelSize, preview.PixelSize);
        var changed = 0;
        for (var y = 0; y < 32; y++) for (var x = 0; x < 48; x++)
        {
            var i = (y * 48 + x) * 4;
            Assert.Equal(before[i + 3], preview.Bgra[i + 3]);
            if (x < 10 || x >= 30 || y < 8 || y >= 22)
                Assert.Equal(before.AsSpan(i, 4).ToArray(), preview.Bgra.AsSpan(i, 4).ToArray());
            else if (!before.AsSpan(i, 3).SequenceEqual(preview.Bgra.AsSpan(i, 3))) changed++;
        }
        Assert.True(changed > 0); Assert.Equal(before, basis.Bgra);
        // The last source pixel must map to a nonempty region inside the last proxy pixel.
        var edge = await ImageEditorSession.PreviewEditAsync(basis, Step(mosaic, new(new(100, 68, 1, 1), 20)), Token);
        Assert.Equal(before, edge.Bgra);
        foreach (var area in new[] { new PixelRect(100, 0, 2, 1), new PixelRect(0, 68, 1, 2) })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ImageEditorSession.PreviewEditAsync(basis, Step(mosaic, new(area)), Token));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageEditorSession.PreviewEditAsync(basis,
            Step(mosaic, new(new(0, 0, 101, 69))), cancelled.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MinimumStrengthOnOnePixelIsExactAndOutOfBoundsAndCancellationCannotWriteOutput(bool mosaic)
    {
        var source = Source(); await using var session = await ImageEditorSession.CreateAsync(source, null, Token);
        var target = Path.Combine(_folder, "neutral.png");
        await session.SaveAsync([Step(mosaic, new(new(0, 0, 1, 1), 1))], target, ImageEncoder.ForExtension("png")!, 0, Token);
        Assert.Equal(Read(source), Read(target));
        var bad = Path.Combine(_folder, "bad.png");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.SaveAsync([Step(mosaic, new(new(40, 24, 16, 16)))], bad, ImageEncoder.ForExtension("png")!, 0, Token));
        Assert.False(File.Exists(bad));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SaveAsync([Step(mosaic, new(new(0, 0, 48, 32)))], bad, ImageEncoder.ForExtension("png")!, 0, cancelled.Token));
        Assert.False(File.Exists(bad));
    }
}
