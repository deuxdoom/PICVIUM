using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Picvium.Core.Imaging;
using Picvium.Imaging.Raw;

namespace Picvium.Imaging.Tests;

// T1-FMT-C3d: DNG variants still produced today (phones, drones, scanners, cinema cameras, Adobe DNG Converter).
public sealed class DngVariantTests
{
    [Theory]
    [InlineData(322)]
    [InlineData(323)]
    public void ExtremeJpegXlTileDimensionsAreRejectedBeforeSegmentDecode(ushort tag)
    {
        ImagingEngine.EnsureInitialized();
        var bytes = SyntheticDng.Write(3, 16, true, 1, jpegXl: true);
        SyntheticDng.SetLong(bytes, tag, uint.MaxValue);
        var before = SHA256.HashData(bytes);
        using var source = new MemoryStream(bytes, writable: false);
        var directories = RawTiffMetadata.Read(source, ImageDecodeLimits.Default, CancellationToken.None)!;
        var error = Assert.Throws<ImageDecodeException>(() =>
            DngJxl.Transcode(source, directories, ImageDecodeLimits.Default, CancellationToken.None));
        Assert.Equal(ImageDecodeFailure.TooLarge, error.Failure);
        Assert.Equal(before, SHA256.HashData(bytes));
    }

    // Engine round trip (libjxl encodes, libjxl decodes), so these prove the DNG rewrite, not JPEG XL itself; the real
    // Samsung DNG 1.7 file in the opt-in corpus is the independent evidence.
    [Theory]
    [InlineData(3, 16, true, 6)]
    [InlineData(1, 12, false, 1)]
    public void JpegXlRawDevelopsExactlyLikeTheUncompressedSamples(int samples, int bits, bool tiled, int orientation)
    {
        var folder = Directory.CreateTempSubdirectory("picvium-dng-jxl-").FullName;
        try
        {
            var plain = Path.Combine(folder, "plain.dng"); var jxl = Path.Combine(folder, "jxl.dng");
            File.WriteAllBytes(plain, SyntheticDng.Write(samples, bits, tiled, orientation, jpegXl: false));
            File.WriteAllBytes(jxl, SyntheticDng.Write(samples, bits, tiled, orientation, jpegXl: true));
            var hash = SHA256.HashData(File.ReadAllBytes(jxl));
            using var expected = ImageDecoder.Decode(plain, CancellationToken.None);
            using var actual = ImageDecoder.Decode(jxl, CancellationToken.None);
            Assert.Equal(ImageFileFormat.CameraRaw, actual.Format);
            Assert.Equal(orientation is 6 ? new ImagePixelSize(48, 64) : new ImagePixelSize(64, 48), actual.Size);
            Assert.Equal(orientation, actual.SourceOrientation);
            Assert.Equal(bits, actual.SourceInfo.RawSampleBits); // the source's declared bits, not the patched copy's 16
            var pixels = TestImages.CopyOut(expected);
            Assert.True(pixels.Where((_, i) => i % 4 != 3).Distinct().Count() > 10);
            Assert.Equal(pixels, TestImages.CopyOut(actual));
            Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(jxl)));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void DamagedOrMismatchedJpegXlRawFailsAndHonorsCancellation()
    {
        var folder = Directory.CreateTempSubdirectory("picvium-dng-jxl-bad-").FullName;
        try
        {
            var good = SyntheticDng.Write(3, 16, true, 1, jpegXl: true);
            var damaged = (byte[])good.Clone();
            var segment = SyntheticDng.FirstSegment(damaged);
            for (var i = 0; i < 16; i++) damaged[segment + i] ^= 0xA5; // no JPEG XL signature/header
            var path = Path.Combine(folder, "damaged.dng"); File.WriteAllBytes(path, damaged);
            Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
            // One row less in ImageLength: the last strip's JPEG XL frame no longer matches the strip.
            var shorter = SyntheticDng.Write(1, 12, false, 1, jpegXl: true);
            SyntheticDng.SetLong(shorter, 257, 47);
            path = Path.Combine(folder, "rows.dng"); File.WriteAllBytes(path, shorter);
            Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
            path = Path.Combine(folder, "good.dng"); File.WriteAllBytes(path, good);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.Decode(path, cancelled.Token));
            var tiny = new ImageDecodeLimits(32, 1_000_000);
            Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None, tiny)).Failure);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>
    /// CC0 DNG variants from raw.pixls.us kept in the dev temp, not the repository: PICVIUM_DNG_CORPUS=1. Writes the
    /// per-file outcome to PICVIUM_DNG_REPORT when set.
    /// </summary>
    [Fact]
    public void DngVariantCorpusReport()
    {
        if (Environment.GetEnvironmentVariable("PICVIUM_DNG_CORPUS") != "1") return;
        var corpus = Environment.GetEnvironmentVariable("PICVIUM_RAW_CORPUS_DIRECTORY") ?? @"F:\temp\Picvium\raw-corpus";
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(corpus, "selected-c3d-dng.json")));
        var previews = Environment.GetEnvironmentVariable("PICVIUM_DNG_PREVIEWS");
        var report = new List<object>();
        foreach (var row in manifest.RootElement.GetProperty("Samples").EnumerateArray())
        {
            var path = Path.Combine(corpus, row.GetProperty("File").GetString()!);
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Equal(row.GetProperty("Sha256").GetString(), hash);
            var clock = Stopwatch.StartNew();
            object outcome;
            try
            {
                using var full = ImageDecoder.Decode(path, CancellationToken.None);
                var elapsed = clock.ElapsedMilliseconds;
                using var thumbnail = ImageDecoder.DecodeThumbnail(path, 160, CancellationToken.None);
                outcome = new { Status = "PASS", full.Format, full.Size, full.SourceOrientation, full.SourceInfo, Thumbnail = thumbnail.Size,
                    DecodeMilliseconds = elapsed };
                if (previews is { Length: > 0 })
                {
                    // Full RAW pixels and the thumbnail path (embedded preview when present) are saved separately.
                    var name = Path.GetFileNameWithoutExtension(path) + ".png";
                    Directory.CreateDirectory(Path.Combine(previews, "full"));
                    Directory.CreateDirectory(Path.Combine(previews, "thumbnail"));
                    using var developed = full.Detach();
                    developed.Thumbnail(480, 480);
                    developed.Write(Path.Combine(previews, "full", name), ImageMagick.MagickFormat.Png);
                    using var small = thumbnail.Detach();
                    small.Write(Path.Combine(previews, "thumbnail", name), ImageMagick.MagickFormat.Png);
                }
            }
            catch (ImageDecodeException ex) { outcome = new { Status = "FAIL", ex.Failure, ex.Message }; }
            Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
            report.Add(new { Id = row.GetProperty("Id").GetInt32(), Camera = row.GetProperty("Make").GetString() + " " + row.GetProperty("Model").GetString(),
                Mode = row.GetProperty("Mode").GetString(), Outcome = outcome, SourceUnchanged = true });
        }
        if (Environment.GetEnvironmentVariable("PICVIUM_DNG_REPORT") is { Length: > 0 } output)
            File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
}
