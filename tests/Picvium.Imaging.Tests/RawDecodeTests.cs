using System.Security.Cryptography;
using System.Text.Json;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// T1-FMT-C2b: verified camera RAW through LibRaw; RGB16 working pixels are never reported as source precision.
public sealed class RawDecodeTests
{
    [Fact]
    public void ViewerRawPreviewIsLabelledAndMissingPreviewFallsBackToFullPixels()
    {
        var token = TestContext.Current.CancellationToken;
        using var preview = ImageDecoder.DecodeRawPreview(TestImages.FixturePath("raw-cfa12-preview.dng"), 2048, token);
        Assert.True(preview.SourceInfo.IsPreview); Assert.True(preview.SourceInfo.IsRaw);
        Assert.Equal(6, preview.SourceOrientation);
        using var full = ImageDecoder.Decode(TestImages.FixturePath("raw-cfa12-preview.dng"), token);
        Assert.False(full.SourceInfo.IsPreview); Assert.Equal(full.SourceOrientation, preview.SourceOrientation);
        using var fallback = ImageDecoder.DecodeRawPreview(TestImages.FixturePath("raw-cfa16.dng"), 2048, token);
        Assert.False(fallback.SourceInfo.IsPreview); Assert.True(fallback.SourceInfo.IsRaw);
    }
    [Theory]
    [InlineData("raw-cfa8-bggr.dng", 8, 1, 64, 48, 32, 24)]
    [InlineData("raw-cfa12-preview.dng", 12, 6, 48, 64, 12, 16)]
    [InlineData("raw-cfa16.dng", 16, 8, 48, 64, 24, 32)]
    public void IndependentDngDecodesUprightWithItsStoredPrecision(string name, int bits, int orientation, int width, int height, int thumbWidth, int thumbHeight)
    {
        var path = TestImages.FixturePath(name);
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.CameraRaw, decoded.Format);
        Assert.Equal(new ImagePixelSize(width, height), decoded.Size);
        Assert.Equal(orientation, decoded.SourceOrientation);
        Assert.True(decoded.SourceInfo.IsRaw);
        Assert.Equal(bits, decoded.SourceInfo.RawSampleBits);
        Assert.Equal((uint)bits, decoded.SourceInfo.ChannelDepth);
        Assert.Null(decoded.SourceInfo.BitsPerPixel);
        Assert.Equal("RAW", decoded.SourceInfo.Metadata!.NativeColorSpace);
        Assert.Equal((64, 48), (decoded.SourceInfo.Metadata.SourceWidth, decoded.SourceInfo.Metadata.SourceHeight));
        Assert.Equal(orientation, decoded.SourceInfo.Metadata.Orientation ?? 1);
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 32, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(thumbWidth, thumbHeight), thumbnail.Size);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void DamagedAndOversizedRawFailWithoutTouchingTheSource()
    {
        var folder = Directory.CreateTempSubdirectory("picvium-raw-").FullName;
        try
        {
            var bytes = File.ReadAllBytes(TestImages.FixturePath("raw-cfa16.dng"));
            var truncated = Path.Combine(folder, "cut.dng");
            File.WriteAllBytes(truncated, bytes[..(bytes.Length / 3)]);
            Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(truncated, CancellationToken.None));
            var gpr = Path.Combine(folder, "camera.gpr");
            File.WriteAllBytes(gpr, bytes);
            Assert.Equal(ImageDecodeFailure.UnsupportedFormat,
                Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(gpr, CancellationToken.None)).Failure);
            var tiny = new ImageDecodeLimits(32, 1_000_000);
            Assert.Equal(ImageDecodeFailure.TooLarge,
                Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(TestImages.FixturePath("raw-cfa16.dng"), CancellationToken.None, tiny)).Failure);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.Decode(TestImages.FixturePath("raw-cfa8-bggr.dng"), cancelled.Token));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>
    /// The CC0 camera corpus of T1-FMT-C1 (kept in the dev temp, not the repository). Opt-in because it develops
    /// 29 full RAW files: PICVIUM_RAW_CORPUS=1.
    /// </summary>
    [Fact]
    public void CameraCorpusDecodesAtTheMeasuredSizeWithPreviewThumbnailsAndUnchangedSources()
    {
        var corpus = Environment.GetEnvironmentVariable("PICVIUM_RAW_CORPUS_DIRECTORY") ?? @"F:\temp\Picvium\raw-corpus";
        if (Environment.GetEnvironmentVariable("PICVIUM_RAW_CORPUS") != "1" || !Directory.Exists(corpus)) return;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Picvium.slnx"))) root = root.Parent;
        using var expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root!.FullName, "devdocs", "codec-audit", "2026-10-13-t1-fmt-c1-cameras.json")));
        var report = new List<object>();
        foreach (var row in expected.RootElement.GetProperty("Results").EnumerateArray())
        {
            var path = Path.Combine(corpus, row.GetProperty("Id").GetInt32() + "." + row.GetProperty("Extension").GetString()!.ToLowerInvariant());
            if (!File.Exists(path)) continue;
            Assert.Equal(row.GetProperty("Sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
            if (row.GetProperty("Status").GetString() != "PASS")
            {
                // C3b has its own measured X3F corpus/rotation tests; this report preserves the C1 RAW21 baseline.
                if (row.GetProperty("Extension").GetString() == "X3F" && ImageFormats.Get(ImageFileFormat.SigmaX3f).IsAvailable)
                {
                    using var x3f = ImageDecoder.Decode(path, CancellationToken.None);
                    Assert.Equal(ImageFileFormat.SigmaX3f, x3f.Format);
                    Assert.Equal(row.GetProperty("Sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
                    report.Add(new { File = Path.GetFileName(path), Status = "PASS (C3b)" });
                    continue;
                }
                Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None));
                report.Add(new { File = Path.GetFileName(path), Status = "rejected (C3 gap)" });
                continue;
            }
            var started = System.Diagnostics.Stopwatch.StartNew();
            using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
            var decodeMs = started.ElapsedMilliseconds;
            var turned = row.GetProperty("Orientation").GetString() is "RightTop" or "LeftBottom" or "LeftTop" or "RightBottom";
            var width = row.GetProperty("Width").GetInt32();
            var height = row.GetProperty("Height").GetInt32();
            Assert.Equal(turned ? new ImagePixelSize(height, width) : new ImagePixelSize(width, height), decoded.Size);
            Assert.True(decoded.SourceInfo.IsRaw);
            started.Restart();
            using var thumbnail = ImageDecoder.DecodeThumbnail(path, 160, CancellationToken.None);
            var thumbnailMs = started.ElapsedMilliseconds;
            Assert.True(Math.Max(thumbnail.Size.Width, thumbnail.Size.Height) <= 160);
            // Upright like the full image (same aspect within the preview's own crop/rounding).
            Assert.True(Math.Abs(thumbnail.Size.Width - thumbnail.Size.Height) <= 1
                || (decoded.Size.Width >= decoded.Size.Height) == (thumbnail.Size.Width >= thumbnail.Size.Height),
                $"{Path.GetFileName(path)}: full {decoded.Size} (orientation {decoded.SourceOrientation}), thumbnail {thumbnail.Size} (orientation {thumbnail.SourceOrientation})");
            Assert.Equal(row.GetProperty("Sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
            report.Add(new
            {
                File = Path.GetFileName(path), decoded.Size.Width, decoded.Size.Height, decoded.SourceOrientation,
                decoded.SourceInfo.RawSampleBits, decoded.SourceInfo.CapturedAt, decoded.SourceInfo.Metadata?.Make, decoded.SourceInfo.Metadata?.Model,
                decoded.SourceInfo.Metadata?.Iso, decoded.SourceInfo.Metadata?.Exposure, decoded.SourceInfo.Metadata?.Aperture,
                ThumbnailWidth = thumbnail.Size.Width, ThumbnailHeight = thumbnail.Size.Height, DecodeMs = decodeMs, ThumbnailMs = thumbnailMs,
            });
        }
        if (Environment.GetEnvironmentVariable("PICVIUM_RAW_REPORT") is { Length: > 0 } output)
            File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Assert.True(report.Count >= 31, $"Only {report.Count} corpus files found.");
    }
}
