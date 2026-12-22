using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Raw;

namespace Picvium.Imaging.Tests;

public sealed class X3fDecodeTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(90, 6)]
    [InlineData(270, 8)]
    public void IndependentX3fShowsFullPixelsRotatedOnceAndNeverInventsSensorBits(int degrees, int orientation)
    {
        if (!RawNative.IsAvailable) return; // this native RID is intentionally absent from other OSes
        var path = TestImages.FixturePath($"hand-x3f-{degrees}.x3f");
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        using var baseline = ImageDecoder.Decode(TestImages.FixturePath("hand-x3f-0.x3f"), CancellationToken.None);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.SigmaX3f, decoded.Format);
        Assert.Equal(degrees == 0 ? new ImagePixelSize(64, 48) : new ImagePixelSize(48, 64), decoded.Size);
        Assert.Equal(orientation, decoded.SourceOrientation);
        Assert.True(decoded.SourceInfo.IsRaw);
        Assert.Null(decoded.SourceInfo.RawSampleBits);
        Assert.Null(decoded.SourceInfo.BitsPerPixel);
        Assert.Null(decoded.SourceInfo.CapturedAt);
        Assert.Equal("Sigma", decoded.SourceInfo.Metadata!.Make);
        Assert.Equal("Independent fixture", decoded.SourceInfo.Metadata.Model);
        Assert.Equal(200u, decoded.SourceInfo.Metadata.Iso);
        var expected = TestImages.CopyOut(baseline); var actual = TestImages.CopyOut(decoded);
        Assert.True(expected.Where((_, i) => i % 4 != 3).Distinct().Count() > 1);
        for (var y = 0; y < 48; y++)
        for (var x = 0; x < 64; x++)
        {
            var (dx, dy) = degrees switch { 90 => (47 - y, x), 270 => (y, 63 - x), _ => (x, y) };
            Assert.Equal(expected.AsSpan((y * 64 + x) * 4, 4).ToArray(), actual.AsSpan((dy * decoded.Size.Width + dx) * 4, 4).ToArray());
        }
        using var thumbnail = ImageDecoder.DecodeThumbnail(path, 32, CancellationToken.None);
        Assert.Equal(degrees == 0 ? new ImagePixelSize(32, 24) : new ImagePixelSize(24, 32), thumbnail.Size);
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Theory]
    [InlineData("offset", ImageDecodeFailure.Corrupt)]
    [InlineData("count", ImageDecodeFailure.TooLarge)]
    [InlineData("section", ImageDecodeFailure.Corrupt)]
    [InlineData("size", ImageDecodeFailure.TooLarge)]
    public void PreflightRejectsBadDirectoriesAndRestoresPosition(string damage, ImageDecodeFailure failure)
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath("hand-x3f-0.x3f"));
        var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4));
        if (damage == "offset") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4), uint.MaxValue);
        if (damage == "count") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(directory + 8), 51);
        if (damage == "section") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(directory + 12), uint.MaxValue);
        if (damage == "size") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), uint.MaxValue);
        using var stream = new MemoryStream(bytes); stream.Position = 5;
        Assert.Equal(failure, Assert.Throws<ImageDecodeException>(() => X3fSource.Validate(stream, ImageDecodeLimits.Default, CancellationToken.None)).Failure);
        Assert.Equal(5, stream.Position);
    }

    [Fact]
    public void PreflightChecksImageSectionsFileSizeAndCancellationBeforeNativeUnpack()
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath("hand-x3f-0.x3f"));
        var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4));
        var section = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(directory + 24));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(section + 16), 100_000);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => X3fSource.Validate(stream, ImageDecodeLimits.Default, CancellationToken.None)).Failure);
        var folder = Directory.CreateTempSubdirectory("picvium-x3f-limits-").FullName;
        try
        {
            var file = Path.Combine(folder, "huge.x3f");
            using var sparse = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite);
            sparse.SetLength(RawTiffMetadata.MaxFileBytes + 1);
            Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => X3fSource.Validate(sparse, ImageDecodeLimits.Default, CancellationToken.None)).Failure);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => ImageDecoder.Decode(TestImages.FixturePath("hand-x3f-0.x3f"), cancelled.Token));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public unsafe void NativeCallbackCancellationAndDamagedPayloadReleaseTheReaders()
    {
        if (!RawNative.IsAvailable) return;
        var bytes = File.ReadAllBytes(TestImages.FixturePath("hand-x3f-0.x3f"));
        var raw = RawNative.Init(1);
        RawNative.Progress progress = (_, _, _, _) => 1;
        try
        {
            RawNative.Configure(raw); RawNative.SetProgress(raw, progress, 0);
            fixed (byte* data = bytes)
            {
                var error = RawNative.Open(raw, data, (nuint)bytes.Length);
                if (error == 0) error = RawNative.Unpack(raw);
                Assert.Equal(-100010, error); // LIBRAW_CANCELLED_BY_CALLBACK, no exception crosses the ABI
            }
        }
        finally { RawNative.Close(raw); GC.KeepAlive(progress); }
        var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4));
        var section = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(directory + 24));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(section + 24), 1); // valid preflight, invalid native row stride
        var folder = Directory.CreateTempSubdirectory("picvium-x3f-native-errors-").FullName;
        try
        {
            var path = Path.Combine(folder, "damaged.x3f"); File.WriteAllBytes(path, bytes);
            for (var i = 0; i < 3; i++)
                Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(exclusive));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ActualCc0X3fCorpusDecodesWithUnknownSourceBitsAndUprightThumbnails()
    {
        if (Environment.GetEnvironmentVariable("PICVIUM_X3F_CORPUS") != "1") return;
        Assert.True(RawNative.IsAvailable);
        var corpus = Environment.GetEnvironmentVariable("PICVIUM_RAW_CORPUS_DIRECTORY") ?? @"F:\temp\Picvium\raw-corpus";
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(corpus, "selected-c3b-cc0.json")));
        var report = new List<object>();
        foreach (var row in manifest.RootElement.GetProperty("Samples").EnumerateArray())
        {
            var path = Path.Combine(corpus, row.GetProperty("File").GetString()!);
            Assert.Equal("https://creativecommons.org/publicdomain/zero/1.0/", row.GetProperty("License").GetString());
            var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Equal(row.GetProperty("Sha256").GetString(), hash);
            using var full = ImageDecoder.Decode(path, CancellationToken.None);
            using var thumbnail = ImageDecoder.DecodeThumbnail(path, 160, CancellationToken.None);
            Assert.Equal(ImageFileFormat.SigmaX3f, full.Format);
            Assert.Null(full.SourceInfo.RawSampleBits);
            Assert.True(Math.Max(thumbnail.Size.Width, thumbnail.Size.Height) <= 160);
            Assert.Equal(full.Size.Width >= full.Size.Height, thumbnail.Size.Width >= thumbnail.Size.Height);
            Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
            report.Add(new { File = Path.GetFileName(path), full.Size, full.SourceOrientation, full.SourceInfo, Thumbnail = thumbnail.Size, SourceUnchanged = true });
        }
        Assert.True(report.Count >= 3);
        if (Environment.GetEnvironmentVariable("PICVIUM_X3F_REPORT") is { Length: > 0 } output)
            File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
}
