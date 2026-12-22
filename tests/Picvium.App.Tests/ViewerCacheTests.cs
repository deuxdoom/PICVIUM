using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Picvium.App.Tests;

public sealed class ViewerCacheTests
{
    [Fact]
    public Task AdjacentImageIsPrefetchedAndAChangedSourceCannotReuseStalePixels()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-viewer-cache-").FullName;
            var first = Path.Combine(folder, "a.bmp");
            var next = Path.Combine(folder, "b.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), first);
            File.Copy(first, next);
            var window = ViewerUi.Show();
            try
            {
                var prefetched = MainWindow.ViewerPrefetchDecodes;
                await ViewerUi.Open(window, first);
                await ViewerUi.Until(() => MainWindow.ViewerPrefetchDecodes > prefetched);
                var native = MainWindow.ViewerNativeDecodes;
                var hits = MainWindow.ViewerCacheHits;
                await ViewerUi.Open(window, next);
                Assert.True(MainWindow.ViewerCacheHits > hits);
                Assert.Equal(native, MainWindow.ViewerNativeDecodes);
                var bytes = File.ReadAllBytes(next);
                Assert.Equal(24, BitConverter.ToInt16(bytes, 28));
                var offset = BitConverter.ToInt32(bytes, 10);
                bytes[offset] = 0; bytes[offset + 1] = 255; bytes[offset + 2] = 255;
                File.WriteAllBytes(next, bytes);
                File.SetLastWriteTimeUtc(next, DateTime.UtcNow.AddMinutes(1));
                await ViewerUi.Open(window, next);
                Assert.True(MainWindow.ViewerNativeDecodes > native);
                var bitmap = (WriteableBitmap)ViewerUi.Control<Image>(window, "Viewer").Source!;
                using var buffer = bitmap.Lock();
                var pixel = new byte[4];
                Marshal.Copy(buffer.Address + (nint)47 * buffer.RowBytes, pixel, 0, 4);
                Assert.Equal(new byte[] { 0, 255, 255, 255 }, pixel);
                Assert.InRange(MainWindow.ViewerCachedBytes, 1, 192L << 20);
            }
            finally { window.Close(); Directory.Delete(folder, recursive: true); }
            Assert.Equal(0, MainWindow.ViewerCachedBytes);
            return 0;
        });

    [Fact]
    public Task FullSizeImagesLargerThanThePerEntryBudgetAreShownWithoutBeingCached()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-viewer-cache-large-").FullName;
            var path = Path.Combine(folder, "large.bmp");
            await Task.Run(() => WriteBmp(path, 5000, 4000), TestContext.Current.CancellationToken);
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, path);
                Assert.Equal(5000, ((Bitmap)ViewerUi.Control<Image>(window, "Viewer").Source!).PixelSize.Width);
                Assert.Equal(0, MainWindow.ViewerCachedBytes);
            }
            finally { window.Close(); Directory.Delete(folder, recursive: true); }
            return 0;
        });

    private static void WriteBmp(string path, int width, int height)
    {
        var stride = (width * 3 + 3) & ~3;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((byte)'B'); writer.Write((byte)'M'); writer.Write(54 + stride * height);
        writer.Write(0); writer.Write(54); writer.Write(40); writer.Write(width); writer.Write(height);
        writer.Write((short)1); writer.Write((short)24); writer.Write(0); writer.Write(stride * height);
        writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        var row = new byte[stride];
        for (var y = 0; y < height; y++) writer.Write(row);
    }
}
