using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Batch;
using Picvium.Core.Imaging;
using Picvium.Imaging.Batch;

namespace Picvium.Imaging.Tests;

public sealed class BatchConverterTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-batch-").FullName;
    private string P(string name) => Path.Combine(_folder, name);
    private string Copy(string fixture, string name)
    {
        var path = P(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(TestImages.FixturePath(fixture), path);
        return path;
    }
    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData("jpg", ImageFileFormat.Jpeg)]
    [InlineData("png", ImageFileFormat.Png)]
    [InlineData("bmp", ImageFileFormat.Bmp)]
    [InlineData("tif", ImageFileFormat.Tiff)]
    [InlineData("webp", ImageFileFormat.WebP)]
    [InlineData("avif", ImageFileFormat.Avif)]
    [InlineData("gif", ImageFileFormat.Gif)]
    public async Task EachEncoderWritesRealUprightPixelsWithoutChangingTheSource(string extension, ImageFileFormat expected)
    {
        var source = Copy("orient-6.jpg", "원본.jpg");
        var hash = SHA256.HashData(File.ReadAllBytes(source));
        var stamp = File.GetLastWriteTimeUtc(source);
        var plan = BatchPlan.Create([source], P("out"), extension);
        var result = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension(extension)!, 95, null, CancellationToken.None);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(0, result.Unprocessed);
        using var saved = ImageDecoder.Decode(plan.Items[0].Target, CancellationToken.None);
        Assert.Equal(expected, saved.Format);
        Assert.Equal(new ImagePixelSize(48, 64), saved.Size);
        var pixels = TestImages.CopyOut(saved);
        var topLeft = TestImages.Rgba(pixels, 48, 12, 16); // blue after EXIF orientation 6
        Assert.InRange(topLeft[2], 220, 255);
        Assert.InRange(topLeft[0], 0, 35);
        using var encoded = new MagickImage(plan.Items[0].Target);
        Assert.Null(encoded.GetExifProfile());
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(source));
        Assert.Empty(Directory.EnumerateFiles(P("out"), "*.tmp"));
    }

    [Fact]
    public async Task FailureExistingTargetsAndDuplicateNamesDoNotStopLaterFiles()
    {
        var a = Copy("pillow.bmp", "one/a.bmp");
        var duplicate = Copy("pillow.bmp", "two/a.bmp");
        File.WriteAllText(P("bad.png"), "damaged file");
        var b = Copy("pillow.bmp", "b.bmp");
        var c = Copy("pillow.bmp", "c.bmp");
        Directory.CreateDirectory(P("out"));
        File.WriteAllText(P("out/b.png"), "keep me");
        var plan = BatchPlan.Create([a, duplicate, P("bad.png"), b, c], P("out"), "png");
        var reports = new List<BatchProgress>();
        var result = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("png")!, 0, new InlineProgress(reports.Add), CancellationToken.None);
        Assert.Equal((2, 1, 2, 0, false), (result.Succeeded, result.Failed, result.Skipped, result.Unprocessed, result.Cancelled));
        Assert.Equal(BatchReason.DuplicateTarget, result.Files[1].Reason);
        Assert.Equal(BatchReason.UnsupportedFormat, result.Files[2].Reason);
        Assert.NotEmpty(result.Files[2].Detail!);
        Assert.Equal(BatchReason.TargetExists, result.Files[3].Reason);
        Assert.Equal("keep me", File.ReadAllText(P("out/b.png")));
        Assert.Equal(5, reports[^1].Completed);
        Assert.Contains(reports, r => r.CurrentSource == c);
        var rerun = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("png")!, 0, null, CancellationToken.None);
        Assert.Equal((0, 1, 4), (rerun.Succeeded, rerun.Failed, rerun.Skipped));
    }

    [Fact]
    public async Task CancellationKeepsCompletedFilesAndLeavesTheRemainderUntouched()
    {
        var a = Copy("pillow.bmp", "a.bmp");
        var b = Copy("pillow.bmp", "b.bmp");
        var plan = BatchPlan.Create([a, b], P("out"), "png");
        using var cancel = new CancellationTokenSource();
        var progress = new InlineProgress(p => { if (p.Completed == 1) cancel.Cancel(); });
        var result = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("png")!, 0, progress, cancel.Token);
        Assert.True(result.Cancelled);
        Assert.Equal((1, 1), (result.Succeeded, result.Unprocessed));
        Assert.True(File.Exists(P("out/a.png")));
        Assert.False(File.Exists(P("out/b.png")));
        Assert.Empty(Directory.EnumerateFiles(P("out"), "*.tmp"));
        var beforeStart = BatchPlan.Create([a], P("never-created"), "png");
        result = await BatchConverter.RunAsync(beforeStart, ImageEncoder.ForExtension("png")!, 0, null, cancel.Token);
        Assert.Equal(1, result.Unprocessed);
        Assert.False(Directory.Exists(P("never-created")));
    }

    [Fact]
    public async Task LongPortableNamesAndUnwritableOutputLocationsReturnRealResults()
    {
        var source = Copy("pillow.bmp", "a.bmp");
        var format = ImageEncoder.ForExtension("png")!;
        var plan = BatchPlan.Create([source], P("out"), "png", new string('x', 230));
        var result = await BatchConverter.RunAsync(plan, format, 0, null, CancellationToken.None);
        Assert.Equal(1, result.Succeeded);
        Assert.True(File.Exists(plan.Items[0].Target));
        File.WriteAllText(P("not-a-folder"), "preserve this file");
        plan = BatchPlan.Create([source], P("not-a-folder"), "png");
        result = await BatchConverter.RunAsync(plan, format, 0, null, CancellationToken.None);
        Assert.Equal(1, result.Failed);
        Assert.Equal(BatchReason.IoError, result.Files[0].Reason);
        Assert.Equal("preserve this file", File.ReadAllText(P("not-a-folder")));
    }

    [Fact]
    public async Task SameFolderSourcesAndTheFinalCommitAreProtected()
    {
        var source = Copy("pillow.bmp", "a.bmp");
        var hash = SHA256.HashData(File.ReadAllBytes(source));
        var plan = BatchPlan.Create([source], _folder, "bmp");
        var result = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("bmp")!, 0, null, CancellationToken.None);
        Assert.Equal(BatchReason.SourceCollision, Assert.Single(result.Files).Reason);
        // Exercise the final non-overwriting move independently of the worker's earlier existence check.
        var target = P("occupied.png");
        File.WriteAllText(target, "existing target");
        Assert.Throws<IOException>(() => ImageEncoder.SaveNew(source, target, ImageEncoder.ForExtension("png")!, 0, CancellationToken.None));
        Assert.Equal("existing target", File.ReadAllText(target));
        Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp"));
    }

    [Fact]
    public async Task MetadataIsRemovedIccAndSixteenBitValuesAreKept()
    {
        ushort[] values = [65535, 0, 1000, 33333, 7, 65000];
        using (var image = TestImages.FromPixels(MemoryMarshal.AsBytes(values.AsSpan()).ToArray(), 2, 1, StorageType.Short, PixelMapping.RGB))
        {
            image.Depth = 16;
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Artist, "Private artist");
            image.SetProfile(exif);
            image.SetProfile(ColorProfiles.AdobeRGB1998);
            image.Comment = "Private comment";
            image.SetAttribute("label", "Private label");
            image.Write(P("deep.png"), MagickFormat.Png);
        }
        var plan = BatchPlan.Create([P("deep.png")], P("out"), "png");
        using (var source = new MagickImage(P("deep.png"))) Assert.NotNull(source.GetColorProfile());
        using (var decoded = ImageDecoder.Decode(P("deep.png"), CancellationToken.None))
        using (var pixelsBeforeExport = decoded.Detach()) Assert.NotNull(pixelsBeforeExport.GetColorProfile());
        var result = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("png")!, 0, null, CancellationToken.None);
        Assert.Equal(1, result.Succeeded);
        using var output = new MagickImage(plan.Items[0].Target);
        Assert.Equal(16U, output.Depth);
        Assert.Null(output.GetExifProfile());
        Assert.True(string.IsNullOrEmpty(output.Comment));
        Assert.Null(output.GetAttribute("label"));
        Assert.Equal(["icc"], output.ProfileNames);
        Assert.Equal(ColorProfiles.SRGB.ToByteArray(), output.GetColorProfile()?.ToByteArray());
        using var pixels = output.GetPixels();
        using var reference = new MagickImage(P("deep.png"));
        Assert.True(reference.TransformColorSpace(ColorProfiles.SRGB));
        using var expected = reference.GetPixels();
        Assert.Equal(expected.ToShortArray(PixelMapping.RGB), pixels.ToShortArray(PixelMapping.RGB));
    }

    [Theory]
    [InlineData("pillow-3page.tif")]
    [InlineData("anim-partial.gif")]
    public async Task MultiImageInputsProduceOnlyTheSelectedStaticImage(string fixture)
    {
        var source = Copy(fixture, fixture);
        var plan = BatchPlan.Create([source], P("out"), "tif");
        var result = await BatchConverter.RunAsync(plan, ImageEncoder.ForExtension("tif")!, 0, null, CancellationToken.None);
        Assert.Equal(1, result.Succeeded);
        using var expected = ImageDecoder.Decode(source, CancellationToken.None);
        using var saved = ImageDecoder.Decode(plan.Items[0].Target, CancellationToken.None);
        Assert.Equal(1, saved.PageCount);
        Assert.Equal(expected.Size, saved.Size);
        Assert.Equal(TestImages.CopyOut(expected), TestImages.CopyOut(saved));
    }

    private sealed class InlineProgress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }
}
