using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;

namespace Picvium.Imaging.Tests;

// T5A-02: ImageUpscaler's processing rules around the engine (D-075), with an in-process fake engine (no GPU).
public sealed class AiUpscaleTests
{
    [Theory]
    [InlineData(2, 40, 20)]
    [InlineData(4, 80, 40)]
    [InlineData(8, 160, 80)]
    public async Task EveryStepIsOneFourTimesInferenceAndTwoTimesIsReducedAfterwards(int scale, int width, int height)
    {
        var engine = new FakeEngine();
        using var source = TestImages.Quadrants(20, 10);
        using var result = await AiUpscaler.UpscaleAsync(source, UpscaleModel.Illustration, scale, engine, null, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(width, height), result.Size);
        var sizes = scale == 8 ? new[] { new ImagePixelSize(20, 10), new ImagePixelSize(40, 20) } : [new ImagePixelSize(20, 10)];
        Assert.Equal(sizes, engine.Calls.Select(c => c.Size));
        Assert.All(engine.Calls, c => Assert.Equal(UpscaleModel.Illustration, c.Model));
        Assert.All(engine.Calls, c => Assert.Equal((8, 2), PngDepthAndColorType(c.Input)));
        Assert.Equal(["Fake GPU"], result.Devices);
        Assert.Equal(scale, result.Plan.Scale);
        Assert.False(result.HasAlpha);
        Assert.False(Directory.Exists(engine.Calls[0].Workspace));
        var pixels = Bgra(result);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels[..4]); // top-left stays red
    }

    [Fact]
    public void TransparentPixelsTakeTheNearestVisibleColorForThirtyTwoSteps()
    {
        // One row: 2 opaque red pixels, then 40 transparent black ones.
        const int width = 42;
        var rgba = new byte[width * 4];
        for (var x = 0; x < 2; x++) { rgba[x * 4] = 255; rgba[x * 4 + 3] = 255; }
        var rgb = AlphaEdges.ColorInput(rgba, width, 1, hasAlpha: true, CancellationToken.None);
        for (var x = 0; x <= 1 + AlphaEdges.Reach; x++) Assert.Equal(255, rgb[x * 3]);
        Assert.Equal(0, rgb[(2 + AlphaEdges.Reach) * 3]);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, rgba[..4]); // the caller's pixels are not changed
        Assert.Equal(0, rgba[8]);
        Assert.Null(AlphaEdges.Extract(rgba, hasAlpha: false));
    }

    [Fact]
    public async Task AlphaIsKeptOutOfTheEngineAndEnlargedSeparately()
    {
        // 60×10: the left 10 columns opaque red, the rest fully transparent black.
        var rgba = new byte[60 * 10 * 4];
        for (var y = 0; y < 10; y++)
            for (var x = 0; x < 10; x++)
            {
                var i = (y * 60 + x) * 4;
                rgba[i] = 255;
                rgba[i + 3] = 255;
            }
        var engine = new FakeEngine();
        using var source = TestImages.FromPixels(rgba, 60, 10, StorageType.Char, PixelMapping.RGBA);
        using var result = await AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 4, engine, null, CancellationToken.None);
        Assert.True(result.HasAlpha);
        using (var input = new MagickImage(engine.Calls[0].Input))
        {
            Assert.False(input.HasAlpha);
            using var pixels = input.GetPixels();
            Assert.Equal(new byte[] { 255, 0, 0 }, pixels.GetValue(9 + AlphaEdges.Reach, 5)!.Take(3).Select(v => (byte)(v >> 8)).ToArray());
            Assert.Equal(new byte[] { 0, 0, 0 }, pixels.GetValue(10 + AlphaEdges.Reach, 5)!.Take(3).Select(v => (byte)(v >> 8)).ToArray());
        }
        var bgra = Bgra(result);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(bgra, 240, 20, 20));
        Assert.Equal(0, Pixel(bgra, 240, 120, 20)[3]);
        Assert.Equal(0, Pixel(bgra, 240, 239, 39)[3]);
        // No dark fringe: the visible edge keeps the red the engine received.
        var edge = Pixel(bgra, 240, 39, 20);
        Assert.True(edge[2] > 200 && edge[3] > 0, string.Join(",", edge));
    }

    [Fact]
    public async Task OpaqueAlphaIsDropped()
    {
        var rgba = new byte[8 * 8 * 4];
        Array.Fill(rgba, (byte)255);
        using var source = TestImages.FromPixels(rgba, 8, 8, StorageType.Char, PixelMapping.RGBA);
        using var result = await AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 2, new FakeEngine(), null, CancellationToken.None);
        Assert.False(result.HasAlpha);
    }

    [Fact]
    public async Task DamagedOrMisSizedEngineResultsAreRejected()
    {
        var noise = new FakeEngine(image =>
        {
            var random = new Random(7);
            var pixels = new byte[image.Width * 4 * image.Height * 4 * 3];
            random.NextBytes(pixels);
            return TestImages.FromPixels(pixels, image.Width * 4, image.Height * 4, StorageType.Char, PixelMapping.RGB);
        });
        using (var source = TestImages.Solid(40, 90, 160, 32, 32))
        {
            var error = await Assert.ThrowsAsync<UpscaleException>(
                () => AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 4, noise, null, CancellationToken.None));
            Assert.Equal(UpscaleFailure.DamagedOutput, error.Failure);
        }
        Assert.False(Directory.Exists(noise.Calls[0].Workspace));
        var threeTimes = new FakeEngine(image =>
        {
            var copy = (MagickImage)image.Clone();
            copy.Resize(new MagickGeometry(image.Width * 3, image.Height * 3) { IgnoreAspectRatio = true });
            return copy;
        });
        using (var source = TestImages.Quadrants(16, 16))
        {
            var error = await Assert.ThrowsAsync<UpscaleException>(
                () => AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 4, threeTimes, null, CancellationToken.None));
            Assert.Equal(UpscaleFailure.DamagedOutput, error.Failure);
        }
        var nothing = new FakeEngine(write: false);
        using (var source = TestImages.Quadrants(16, 16))
        {
            var error = await Assert.ThrowsAsync<UpscaleException>(
                () => AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 4, nothing, null, CancellationToken.None));
            Assert.Equal(UpscaleFailure.DamagedOutput, error.Failure);
        }
    }

    [Fact]
    public async Task SizesOverTheLimitsStopBeforeTheEngine()
    {
        var engine = new FakeEngine();
        using var source = TestImages.Solid(1, 2, 3, 8193, 1);
        var error = await Assert.ThrowsAsync<UpscaleException>(
            () => AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 2, engine, null, CancellationToken.None));
        Assert.Equal(UpscaleFailure.TooLarge, error.Failure);
        Assert.Empty(engine.Calls);
    }

    [Fact]
    public async Task CancellationStopsTheRunAndRemovesItsWorkspace()
    {
        var engine = new FakeEngine(wait: true);
        using var source = TestImages.Quadrants(16, 16);
        using var cancel = new CancellationTokenSource();
        var run = AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 4, engine, null, cancel.Token);
        await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.False(Directory.Exists(engine.Calls[0].Workspace));
    }

    [Fact]
    public async Task ProgressIsTheEnginesTileProgressPerStep()
    {
        var reports = new List<UpscaleProgress>();
        using var source = TestImages.Quadrants(16, 16);
        using var _ = await AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 8, new FakeEngine(), new Recorder(reports), CancellationToken.None);
        Assert.Equal(
        [
            new(UpscaleStage.Inferring, 1, 2, 0), new(UpscaleStage.Inferring, 1, 2, 0.5),
            new(UpscaleStage.Inferring, 2, 2, 0), new(UpscaleStage.Inferring, 2, 2, 0.5),
            new(UpscaleStage.Finishing, 2, 2, null),
        ], reports);
    }

    [Fact]
    public async Task TheComparisonShowsTheMostDetailedRegionAtFullSize()
    {
        // 200×200 flat gray with a 30×30 checkerboard near the top-right corner.
        var rgb = new byte[200 * 200 * 3];
        Array.Fill(rgb, (byte)128);
        for (var y = 10; y < 40; y++)
            for (var x = 150; x < 180; x++)
                if ((x + y) % 2 == 0) rgb[(y * 200 + x) * 3] = rgb[(y * 200 + x) * 3 + 1] = rgb[(y * 200 + x) * 3 + 2] = 0;
        using var source = TestImages.FromPixels(rgb, 200, 200, StorageType.Char, PixelMapping.RGB);
        using var result = await AiUpscaler.UpscaleAsync(source, UpscaleModel.Photo, 4, new FakeEngine(), null, CancellationToken.None);
        var (x0, y0) = result.DetailedRegion(64, 64, CancellationToken.None);
        Assert.True(x0 <= 150 && x0 + 64 >= 180 && y0 <= 10 && y0 + 64 >= 40, $"{x0},{y0}");
        var (before, after, size) = result.CompareCrop(256, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(256, 256), size);
        Assert.Equal(before.Length, after.Length);
        // The fake engine is a nearest enlargement, so both crops are the same pixels.
        Assert.Equal(before, after);
        Assert.Contains((byte)0, after);
    }

    [Theory]
    [InlineData(0.29, 0.0, true)]
    [InlineData(0.11, 0.21, true)]
    [InlineData(0.11, 0.19, false)]
    [InlineData(0.09, 0.90, false)]
    public void DamageThresholdsAreImageUpscalers(double color, double noise, bool damaged)
        => Assert.Equal(damaged, OutputIntegrity.IsDamaged(new IntegrityMetrics(color, noise)));

    [Fact]
    public void AFaithfulEnlargementMeasuresNoColorError()
    {
        using var source = TestImages.Quadrants(64, 64);
        using var enlarged = (MagickImage)source.Clone();
        enlarged.FilterType = FilterType.Point;
        enlarged.Resize(new MagickGeometry(256, 256) { IgnoreAspectRatio = true });
        var metrics = OutputIntegrity.Measure(source, enlarged);
        Assert.True(metrics.ColorError < 0.01, metrics.ToString());
        Assert.False(OutputIntegrity.IsDamaged(metrics));
    }

    internal static byte[] Bgra(UpscaledImage image)
    {
        var bytes = new byte[image.Size.PixelCount * 4];
        unsafe
        {
            fixed (byte* pointer = bytes)
                image.CopyBgraTo((nint)pointer, image.Size.Width * 4, CancellationToken.None);
        }
        return bytes;
    }

    internal static byte[] Pixel(byte[] bgra, int width, int x, int y) => bgra.AsSpan((y * width + x) * 4, 4).ToArray();

    private static (int Depth, int ColorType) PngDepthAndColorType(byte[] png)
    {
        var header = png.AsSpan(0, 26);
        Assert.Equal("IHDR"u8.ToArray(), header[12..16].ToArray());
        return (header[24], header[25]);
    }

    private sealed class Recorder(List<UpscaleProgress> reports) : IProgress<UpscaleProgress>
    {
        public void Report(UpscaleProgress value) => reports.Add(value);
    }

    /// <summary>Writes a nearest-neighbour 4× enlargement (or <c>result</c>'s image) like a well-behaved engine.</summary>
    private sealed class FakeEngine(Func<MagickImage, MagickImage>? result = null, bool write = true, bool wait = false) : IUpscaleEngine
    {
        public List<(ImagePixelSize Size, UpscaleModel Model, string Workspace, byte[] Input)> Calls { get; } = [];

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<string>> InferAsync(string input, string output, UpscaleModel model, ImagePixelSize size,
            string workspace, Action<double> progress, CancellationToken token)
        {
            // Keep the bytes: the pipeline removes its step files.
            Calls.Add((size, model, workspace, await File.ReadAllBytesAsync(input, token)));
            Started.TrySetResult();
            if (wait) await Task.Delay(Timeout.Infinite, token);
            progress(0.5);
            if (!write) return ["Fake GPU"];
            using var image = new MagickImage(input);
            Assert.Equal(size, new ImagePixelSize((int)image.Width, (int)image.Height));
            using var enlarged = result?.Invoke(image) ?? Nearest(image);
            enlarged.Write(output, MagickFormat.Png);
            return ["Fake GPU"];
        }

        private static MagickImage Nearest(MagickImage image)
        {
            var copy = (MagickImage)image.Clone();
            copy.FilterType = FilterType.Point;
            copy.Resize(new MagickGeometry(image.Width * 4, image.Height * 4) { IgnoreAspectRatio = true });
            return copy;
        }
    }
}
