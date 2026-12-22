using System.IO.Compression;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.App.Localization;
using Picvium.Core.Theming;

namespace Picvium.App.Tests;

public sealed class AssetCacheTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-asset-cache-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void PackedFontsRestoreEveryByteAndOriginalOtfTakesPrecedence()
    {
        var expected = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fonts", "Pretendard-Regular.otf"));
        var path = Path.Combine(_folder, "font.otf");
        using (var output = File.Create(path + ".br"))
        using (var packer = new BrotliStream(output, CompressionLevel.Fastest)) packer.Write(expected);
        Assert.Equal(expected, FontFile.Read(path, TestContext.Current.CancellationToken));
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, FontFile.Read(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PackedFontsObserveCancellationAndRejectExcessiveExpansion()
    {
        var path = Path.Combine(_folder, "font.otf");
        using (var output = File.Create(path + ".br"))
        using (var packer = new BrotliStream(output, CompressionLevel.Fastest))
        {
            var chunk = new byte[1 << 20];
            for (var i = 0; i < 65; i++) packer.Write(chunk);
        }
        Assert.Throws<OperationCanceledException>(() => FontFile.Read(path, new CancellationToken(true)));
        Assert.Throws<InvalidDataException>(() => FontFile.Read(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public Task IconPixelsRoundTripAndContentScaleAndCorruptionInvalidateCache()
        => ViewerUi.Run(async () =>
        {
            var path = IconBitmapCache.EntryPath(_folder, new IconThemeFile([1, 2, 3], true), 20);
            Assert.NotEqual(path, IconBitmapCache.EntryPath(_folder, new IconThemeFile([1, 2, 4], true), 20));
            Assert.NotEqual(path, IconBitmapCache.EntryPath(_folder, new IconThemeFile([1, 2, 3], true), 40));
            using var original = new WriteableBitmap(new PixelSize(20, 20), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            IconBitmapCache.Write(path, original, TestContext.Current.CancellationToken);
            using (var cached = IconBitmapCache.Read(path, 20))
            {
                Assert.NotNull(cached);
                Assert.Equal(original.PixelSize, cached.PixelSize);
            }
            Assert.Null(IconBitmapCache.Read(path, 10));
            File.WriteAllBytes(path, [137, 80, 78, 71]);
            Assert.Null(IconBitmapCache.Read(path, 20));
            Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
            await Task.CompletedTask;
            return 0;
        });
}
