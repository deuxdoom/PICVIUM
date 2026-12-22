using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class ThumbnailCacheTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-thumbnails-").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    [Fact]
    public void DiskCacheSurvivesNewInstanceRejectsCorruptionAndDetectsSameTimestampContentChange()
    {
        var token = TestContext.Current.CancellationToken; var source = Path.Combine(_root, "source.bmp");
        File.Copy(TestImages.FixturePath("pillow.bmp"), source);
        var original = File.ReadAllBytes(source); var stamp = File.GetLastWriteTimeUtc(source);
        var cache = new ThumbnailDiskCache(Path.Combine(_root, "cache")); var key = cache.Key(source, 160, token)!;
        var pixels = new ThumbnailPixels(new ImagePixelSize(2, 2), Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        cache.Store(key, pixels, token);
        var second = new ThumbnailDiskCache(Path.Combine(_root, "cache"));
        Assert.Equal(pixels.Bgra, second.Read(key, token)!.Bgra);
        var changed = original.ToArray(); changed[^1] ^= 1; File.WriteAllBytes(source, changed); File.SetLastWriteTimeUtc(source, stamp);
        Assert.NotEqual(key, second.Key(source, 160, token));
        var path = Directory.GetFiles(Path.Combine(_root, "cache"), "*.pvthumb").Single();
        var bad = File.ReadAllBytes(path); bad[^1] ^= 1; File.WriteAllBytes(path, bad); Assert.Null(second.Read(key, token));
    }
    [Theory]
    [InlineData(1, 40, 20)]
    [InlineData(6, 20, 40)]
    public void EmbeddedJpegThumbnailIsUsedOnlyWithExplicitUprightOrientation(int orientation, int width, int height)
    {
        var path = Path.Combine(_root, "with-preview.jpg");
        using var main = TestImages.Quadrants(400, 200); using var preview = TestImages.Solid(0, 255, 0, 80, 40);
        var jpeg = preview.ToByteArray(MagickFormat.Jpeg);
        using var exif = new MemoryStream(); using (var writer = new BinaryWriter(exif, System.Text.Encoding.UTF8, true))
        {
            writer.Write("Exif\0\0II"u8); writer.Write((ushort)42); writer.Write(8U);
            void Tag(ushort tag, ushort type, uint value) { writer.Write(tag); writer.Write(type); writer.Write(1U); writer.Write(value); }
            writer.Write((ushort)1); Tag(274, 3, (uint)orientation); writer.Write(26U);
            writer.Write((ushort)3); Tag(274, 3, (uint)orientation); Tag(513, 4, 68); Tag(514, 4, (uint)jpeg.Length); writer.Write(0U); writer.Write(jpeg);
        }
        main.SetProfile(new ExifProfile(exif.ToArray())); main.Orientation=(Orientation)orientation; main.Write(path, MagickFormat.Jpeg);
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        using var decoded = ImageDecoder.DecodeThumbnail(path, 40, TestContext.Current.CancellationToken);
        Assert.Equal(new ImagePixelSize(width, height), decoded.Size);
        using var result = decoded.Detach(); using var pixels = result.GetPixels(); var center = pixels.GetPixel(width / 2, height / 2).ToColor()!;
        Assert.True(center.G > center.R * 2 && center.G > center.B * 2); Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
    }
}
