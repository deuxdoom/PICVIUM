using System.Diagnostics;
using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;

namespace Picvium.Imaging.Tests;

// T5A-02 opt-in GPU regression (PICVIUM_GPU_TESTS=1): the verified engine in lib/realesrgan on a Vulkan GPU with
// independent synthetic inputs (MASTER_SPEC [20.4]). Comparison with ImageUpscaler's own outputs needs the user's approval
// to run ImageUpscaler and is not part of this suite.
public sealed class AiUpscaleGpuTests
{
    private static RealEsrganEngine? Engine
    {
        get
        {
            if (Environment.GetEnvironmentVariable("PICVIUM_GPU_TESTS") != "1") return null;
            RealEsrganEngine.Check(RealEsrganEngine.InstalledFolder, out var engine);
            return engine;
        }
    }

    [Theory]
    [InlineData(UpscaleModel.Photo, 2)]
    [InlineData(UpscaleModel.Photo, 4)]
    [InlineData(UpscaleModel.Photo, 8)]
    [InlineData(UpscaleModel.Illustration, 2)]
    [InlineData(UpscaleModel.Illustration, 4)]
    [InlineData(UpscaleModel.Illustration, 8)]
    public async Task SyntheticImagesKeepSizeColorAndTransparency(UpscaleModel model, int scale)
    {
        if (Engine is not { } engine) return;
        foreach (var (name, create) in Inputs)
        {
            using var source = create();
            var size = new ImagePixelSize((int)source.Width, (int)source.Height);
            var timer = Stopwatch.StartNew();
            using var result = await AiUpscaler.UpscaleAsync(source, model, scale, engine, null, CancellationToken.None);
            TestContext.Current.TestOutputHelper?.WriteLine($"{name} {model} {scale}x: {timer.Elapsed.TotalSeconds:F1}s on {string.Join(", ", result.Devices)}");
            Assert.Equal(new ImagePixelSize(size.Width * scale, size.Height * scale), result.Size);
            Assert.NotEmpty(result.Devices);
            var bgra = AiUpscaleTests.Bgra(result);
            var width = result.Size.Width;
            switch (name)
            {
                case "transparent":
                    Assert.True(result.HasAlpha);
                    Assert.Equal(0, AiUpscaleTests.Pixel(bgra, width, 0, 0)[3]);
                    Assert.Equal(255, AiUpscaleTests.Pixel(bgra, width, width / 2, width / 2)[3]);
                    // No dark halo: visible edge pixels keep the disc's blue.
                    var edge = Enumerable.Range(0, result.Size.Height).Select(y => AiUpscaleTests.Pixel(bgra, width, width / 2, y))
                        .Where(p => p[3] is >= 64 and < 255).ToArray();
                    Assert.NotEmpty(edge);
                    Assert.All(edge, p => Assert.True(p[0] > 150, string.Join(",", p)));
                    break;
                case "gray":
                    Assert.False(result.HasAlpha);
                    for (var i = 0; i < bgra.Length; i += 4 * 97)
                        Assert.True(Math.Abs(bgra[i] - bgra[i + 1]) <= 12 && Math.Abs(bgra[i + 1] - bgra[i + 2]) <= 12, $"{bgra[i]},{bgra[i + 1]},{bgra[i + 2]}");
                    break;
                default:
                    Assert.False(result.HasAlpha);
                    break;
            }
        }
    }

    /// <summary>
    /// Peak commit of a tiny and of the largest 4× step (1732×1732 → 48 MP) against <see cref="RealEsrganEngine.MemoryLimit"/>.
    /// </summary>
    [Theory]
    [InlineData(64, 48)]
    [InlineData(1732, 1732)]
    public async Task StepsStayUnderTheMemoryLimit(int width, int height)
    {
        if (Engine is not { } engine) return;
        var size = new ImagePixelSize(width, height);
        var workspace = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"picvium-gpu-{Guid.NewGuid():N}")).FullName;
        try
        {
            var pixels = new byte[size.PixelCount * 3];
            for (var y = 0; y < size.Height; y++)
                for (var x = 0; x < size.Width; x++)
                {
                    var i = (y * size.Width + x) * 3;
                    pixels[i] = (byte)(x * 7 + y);
                    pixels[i + 1] = (byte)((x ^ y) * 3);
                    pixels[i + 2] = (byte)(y * 5);
                }
            var input = Path.Combine(workspace, "input.png");
            using (var image = TestImages.FromPixels(pixels, (uint)size.Width, (uint)size.Height, StorageType.Char, PixelMapping.RGB))
                image.Write(input, MagickFormat.Png);
            var output = Path.Combine(workspace, "output.png");
            var timer = Stopwatch.StartNew();
            var run = await RealEsrganEngine.RunAsync(engine.StartInfo(input, output, UpscaleModel.Photo, workspace),
                RealEsrganEngine.MemoryLimit(size), null, CancellationToken.None);
            var limit = RealEsrganEngine.MemoryLimit(size);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{size} 4x: {timer.Elapsed.TotalSeconds:F1}s, peak commit {run.PeakMemory / (1 << 20)} MiB of {limit / (1 << 20)} MiB");
            Assert.True(File.Exists(output));
            Assert.True(run.PeakMemory < limit);
        }
        finally { Directory.Delete(workspace, recursive: true); }
    }

    private static readonly (string Name, Func<MagickImage> Create)[] Inputs =
    [
        ("rgb", () => TestImages.Quadrants(64, 48)),
        ("transparent", () =>
        {
            var rgba = new byte[64 * 64 * 4];
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                    if ((x - 32) * (x - 32) + (y - 32) * (y - 32) <= 20 * 20)
                    {
                        var i = (y * 64 + x) * 4;
                        rgba[i + 2] = 230;
                        rgba[i + 3] = 255;
                    }
            return TestImages.FromPixels(rgba, 64, 64, StorageType.Char, PixelMapping.RGBA);
        }),
        ("gray", () =>
        {
            var rgb = new byte[64 * 32 * 3];
            for (var i = 0; i < rgb.Length; i += 3) rgb[i] = rgb[i + 1] = rgb[i + 2] = (byte)(i / 3 % 64 * 4);
            return TestImages.FromPixels(rgb, 64, 32, StorageType.Char, PixelMapping.RGB);
        }),
        ("text", () =>
        {
            var rgb = new byte[64 * 64 * 3];
            Array.Fill(rgb, (byte)255);
            for (var y = 8; y < 56; y += 6)
                for (var x = 8; x < 56; x++)
                    if ((x / 3 + y) % 4 != 0) rgb[(y * 64 + x) * 3] = rgb[(y * 64 + x) * 3 + 1] = rgb[(y * 64 + x) * 3 + 2] = 0;
            return TestImages.FromPixels(rgb, 64, 64, StorageType.Char, PixelMapping.RGB);
        }),
    ];
}
