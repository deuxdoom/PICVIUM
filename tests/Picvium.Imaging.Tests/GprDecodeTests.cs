using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Raw;

namespace Picvium.Imaging.Tests;

// T1-FMT-C3c: GoPro GPR through the isolated GPR SDK worker and LibRaw. The fixtures are an independent 12-bit CFA DNG
// encoded once by the SDK writer (FixtureGenerator/make-gpr-fixtures.ps1); real GoPro files are the opt-in corpus.
public sealed class GprDecodeTests
{
    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, "lib", "Picvium.Gpr.exe");

    [Fact]
    public void DetectionNeedsTheLittleEndianGoProSignature()
    {
        Assert.Equal(ImageFileFormat.GoProGpr, ImageFormats.Detect("II*\0"u8, ".gpr"));
        Assert.Equal(ImageFileFormat.GoProGpr, ImageFormats.Detect("II*\0"u8, ".GPR"));
        Assert.Null(ImageFormats.Detect("MM\0*"u8, ".gpr"));
        Assert.Equal(ImageFileFormat.CameraRaw, ImageFormats.Detect("II*\0"u8, ".dng"));
        Assert.Equal(ImageFileFormat.Jpeg, ImageFormats.Detect([0xFF, 0xD8, 0xFF, 0xE0], ".gpr"));
        Assert.Equal(new[] { "gpr" }, ImageFormats.Get(ImageFileFormat.GoProGpr).Extensions);
        Assert.Equal(GprDecoder.IsAvailable, ImageFormats.All.Any(f => f.Format == ImageFileFormat.GoProGpr));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(8)]
    public void IndependentGprShowsFullPixelsOrientedOnceWithSourceMetadata(int orientation)
    {
        if (!GprDecoder.IsAvailable) return; // the worker is built and verified for Windows x64 only
        var path = TestImages.FixturePath($"hand-gpr-{orientation}.gpr");
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        using var baseline = ImageDecoder.Decode(TestImages.FixturePath("hand-gpr-1.gpr"), CancellationToken.None);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        var turned = orientation is 6 or 8;
        Assert.Equal(ImageFileFormat.GoProGpr, decoded.Format);
        Assert.Equal(turned ? new ImagePixelSize(48, 64) : new ImagePixelSize(64, 48), decoded.Size);
        Assert.Equal(orientation, decoded.SourceOrientation);
        Assert.True(decoded.SourceInfo.IsRaw);
        Assert.Null(decoded.SourceInfo.RawSampleBits); // declared 16-bit VC-5 samples are not the source precision
        Assert.Null(decoded.SourceInfo.BitsPerPixel);
        Assert.Null(decoded.SourceInfo.CapturedAt); // the fixture has no DateTimeOriginal
        Assert.Equal("Picvium", decoded.SourceInfo.Metadata!.Make);
        Assert.Equal("Synthetic CFA", decoded.SourceInfo.Metadata.Model);
        Assert.Equal(orientation, decoded.SourceInfo.Metadata.Orientation);
        Assert.Equal((64, 48), (decoded.SourceInfo.Metadata.SourceWidth, decoded.SourceInfo.Metadata.SourceHeight));
        var expected = TestImages.CopyOut(baseline);
        // Stored quadrants: red, green / blue, gray (BGRA). The developed colors keep their dominant channel.
        Assert.True(Dominant(expected, 16, 12, 2) && Dominant(expected, 48, 12, 1) && Dominant(expected, 16, 36, 0));
        var actual = TestImages.CopyOut(decoded);
        for (var y = 0; y < 48; y++)
        for (var x = 0; x < 64; x++)
        {
            var (dx, dy) = orientation switch { 2 => (63 - x, y), 6 => (47 - y, x), 8 => (y, 63 - x), _ => (x, y) };
            Assert.Equal(expected.AsSpan((y * 64 + x) * 4, 4).ToArray(), actual.AsSpan((dy * decoded.Size.Width + dx) * 4, 4).ToArray());
        }
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 32, CancellationToken.None);
        Assert.Equal(turned ? new ImagePixelSize(24, 32) : new ImagePixelSize(32, 24), thumbnail.Size);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void DamagedTruncatedAndNonVc5GprFailWithoutTouchingTheSource()
    {
        if (!GprDecoder.IsAvailable) return;
        var bytes = File.ReadAllBytes(TestImages.FixturePath("hand-gpr-1.gpr"));
        var (tile, count) = Tile(bytes);
        var folder = Directory.CreateTempSubdirectory("picvium-gpr-").FullName;
        try
        {
            var cut = Path.Combine(folder, "cut.gpr");
            File.WriteAllBytes(cut, bytes[..(tile + count / 2)]);
            Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(cut, CancellationToken.None)).Failure);
            // A valid preflight with one inverted VC-5 header byte crashes the SDK (access violation, measured in C3c).
            // Only the worker process dies; the viewer reports a damaged file, every time.
            var header = (byte[])bytes.Clone();
            header[tile + 8] ^= 0xFF;
            var broken = Path.Combine(folder, "broken.gpr");
            File.WriteAllBytes(broken, header);
            for (var i = 0; i < 3; i++)
                Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(broken, CancellationToken.None)).Failure);
            using var exclusive = new FileStream(broken, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(SHA256.HashData(header), SHA256.HashData(exclusive));
            var tiny = new ImageDecodeLimits(32, 1_000_000);
            Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(
                () => ImageDecoder.Decode(TestImages.FixturePath("hand-gpr-1.gpr"), CancellationToken.None, tiny)).Failure);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.Decode(TestImages.FixturePath("hand-gpr-1.gpr"), cancelled.Token));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void WorkerBoundsMemoryTimeOutputAndForeignAnswers()
    {
        if (!GprWorker.IsAvailable) return;
        var gpr = File.ReadAllBytes(TestImages.FixturePath("hand-gpr-1.gpr"));
        var result = GprWorker.Convert(gpr, 1 << 20, 256L << 20, CancellationToken.None);
        Assert.Equal((64, 48), (result.Width, result.Height));
        Assert.True(result.Dng.AsSpan().StartsWith("II*\0"u8));
        // An answer larger than the sensor allows is refused before it is read.
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(
            () => GprWorker.Convert(gpr, 1024, 256L << 20, CancellationToken.None)).Failure);
        // 64 MiB of input cannot be buffered under a 32 MiB job limit.
        var large = new byte[64 << 20];
        gpr.CopyTo(large, 0);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(
            () => GprWorker.Convert(large, 1 << 20, 32L << 20, CancellationToken.None)).Failure);
        // The time limit and the caller's token both end the process mid-request.
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(
            () => GprWorker.Convert(Program, large, 1 << 20, 1L << 30, TimeSpan.FromMilliseconds(1), CancellationToken.None)).Failure);
        using (var soon = new CancellationTokenSource(TimeSpan.FromMilliseconds(1)))
            Assert.ThrowsAny<OperationCanceledException>(() => GprWorker.Convert(large, 1 << 20, 1L << 30, soon.Token));
        // A program that does not speak PVGR1 (sort.exe reads the request and prints lines) is a damaged answer.
        var foreign = Path.Combine(Environment.SystemDirectory, "sort.exe");
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(
            () => GprWorker.Convert(foreign, gpr, 1 << 20, 256L << 20, GprWorker.Timeout, CancellationToken.None)).Failure);
        Assert.True(SpinWait.SpinUntil(() => Workers() == 0, TimeSpan.FromSeconds(10)));
    }

    /// <summary>
    /// Real GoPro files kept in the dev temp, not the repository (HERO5/6/7/9 and Fusion from the GPR SDK repository,
    /// HERO7 CC0 from raw.pixls.us): PICVIUM_GPR_CORPUS=1.
    /// </summary>
    [Fact]
    public void GoProCorpusDecodesFullFramesWithSourceMetadataAndUnchangedFiles()
    {
        if (Environment.GetEnvironmentVariable("PICVIUM_GPR_CORPUS") != "1") return;
        Assert.True(GprDecoder.IsAvailable);
        var corpus = Environment.GetEnvironmentVariable("PICVIUM_RAW_CORPUS_DIRECTORY") ?? @"F:\temp\Picvium\raw-corpus";
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(corpus, "selected-c3c-gpr.json")));
        var previews = Environment.GetEnvironmentVariable("PICVIUM_GPR_PREVIEWS");
        var report = new List<object>();
        foreach (var row in manifest.RootElement.GetProperty("Samples").EnumerateArray())
        {
            var path = Path.Combine(corpus, row.GetProperty("File").GetString()!);
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Equal(row.GetProperty("Sha256").GetString(), hash);
            var clock = Stopwatch.StartNew();
            using var full = ImageDecoder.Decode(path, CancellationToken.None);
            var elapsed = clock.ElapsedMilliseconds;
            using var thumbnail = ImageDecoder.DecodeThumbnail(path, 160, CancellationToken.None);
            Assert.Equal(ImageFileFormat.GoProGpr, full.Format);
            Assert.Null(full.SourceInfo.RawSampleBits);
            Assert.Equal("GoPro", full.SourceInfo.Metadata!.Make);
            Assert.NotNull(full.SourceInfo.CapturedAt);
            Assert.True(full.Size.PixelCount >= 9_000_000);
            Assert.True(Math.Max(thumbnail.Size.Width, thumbnail.Size.Height) <= 160);
            Assert.Equal(full.Size.Width >= full.Size.Height, thumbnail.Size.Width >= thumbnail.Size.Height);
            Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
            if (previews is { Length: > 0 })
            {
                Directory.CreateDirectory(previews);
                using var preview = ImageDecoder.DecodeThumbnail(path, 640, CancellationToken.None).Detach();
                preview.Write(Path.Combine(previews, Path.GetFileNameWithoutExtension(path) + ".png"), ImageMagick.MagickFormat.Png);
            }
            report.Add(new { File = row.GetProperty("File").GetString(), full.Size, full.SourceOrientation, full.SourceInfo,
                Thumbnail = thumbnail.Size, DecodeMilliseconds = elapsed, SourceUnchanged = true });
        }
        Assert.Equal(7, report.Count);
        if (Environment.GetEnvironmentVariable("PICVIUM_GPR_REPORT") is { Length: > 0 } output)
            File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static bool Dominant(byte[] bgra, int x, int y, int channel)
    {
        var pixel = bgra.AsSpan((y * 64 + x) * 4, 3);
        return pixel[channel] > pixel[(channel + 1) % 3] + 40 && pixel[channel] > pixel[(channel + 2) % 3] + 40;
    }

    private static (int Offset, int Count) Tile(byte[] gpr)
    {
        var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(gpr.AsSpan(4));
        int offset = 0, count = 0;
        for (var i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(gpr.AsSpan(directory)); i++)
        {
            var entry = gpr.AsSpan(directory + 2 + 12 * i, 12);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            if (tag == 324) offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            if (tag == 325) count = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
        }
        return (offset, count);
    }

    private static int Workers() => Process.GetProcessesByName("Picvium.Gpr").Count(p =>
    {
        using (p)
        {
            try { return string.Equals(p.MainModule?.FileName, Program, StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
        }
    });
}
