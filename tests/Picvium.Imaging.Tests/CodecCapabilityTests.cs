using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ImageMagick;
using Xunit;

namespace Picvium.Imaging.Tests;

// Tests probe the engine directly; these are not the production decoding API.
public sealed class CodecCapabilityTests(ITestOutputHelper output)
{
    private const uint Width = 64;
    private const uint Height = 48;

    [Fact]
    public void RuntimeAndFormatClaimsAreRecorded()
    {
        Assert.Equal(16U, Quantum.Depth);
        Record("runtime", new
        {
            OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            MagickNET.Version,
            MagickNET.ImageMagickVersion,
            MagickNET.Delegates,
            MagickNET.Features,
            QuantumDepth = Quantum.Depth,
            Formats = MagickNET.SupportedFormats
                .Where(f => new[] { MagickFormat.Jpeg, MagickFormat.Png, MagickFormat.WebP,
                    MagickFormat.Avif, MagickFormat.Bmp, MagickFormat.Gif }.Contains(f.Format))
                .Select(f => new { Format = f.Format.ToString(), ModuleFormat = f.ModuleFormat.ToString(), f.SupportsReading,
                    f.SupportsWriting, f.SupportsMultipleFrames, f.Version }).ToArray(),
        });
    }

    [Theory]
    [InlineData(MagickFormat.Jpeg, false, 8.0, 60)]
    [InlineData(MagickFormat.Png, false, 0.0, 0)]
    // WebP uses 4:2:0 chroma sampling; sharp color edges have larger local errors than JPEG 4:4:4.
    [InlineData(MagickFormat.WebP, false, 8.0, 96)]
    [InlineData(MagickFormat.WebP, true, 0.0, 0)]
    [InlineData(MagickFormat.Avif, false, 12.0, 80)]
    [InlineData(MagickFormat.Bmp, false, 0.0, 0)]
    [InlineData(MagickFormat.Gif, false, 0.0, 0)]
    public void ColorPatternRoundTrips(MagickFormat format, bool lossless, double meanLimit, int maxLimit)
    {
        using var source = ColorPattern();
        Configure(source, format, lossless);
        var encoded = source.ToByteArray(format);
        AssertSignature(encoded, format);
        using var decoded = new MagickImage(encoded);
        AssertDimensions(decoded);
        Assert.Equal(format, decoded.Format);
        using var sourcePixels = source.GetPixels();
        using var decodedPixels = decoded.GetPixels();
        var expected = sourcePixels.ToByteArray(PixelMapping.RGB)!;
        var actual = decodedPixels.ToByteArray(PixelMapping.RGB)!;
        Assert.Equal(expected.Length, actual.Length);
        var errors = expected.Zip(actual, (a, b) => Math.Abs(a - b)).ToArray();
        var mean = errors.Average();
        var maximum = errors.Max();
        Record($"color-{format}-{lossless}", new { Format = format.ToString(), lossless,
            EncodedBytes = encoded.Length, MeanAbsoluteError = mean, MaximumError = maximum,
            MeanLimit = meanLimit, MaximumLimit = maxLimit, Width = decoded.Width, Height = decoded.Height });
        Assert.True(mean <= meanLimit, $"{format}: mean error {mean} > {meanLimit}");
        Assert.True(maximum <= maxLimit, $"{format}: maximum error {maximum} > {maxLimit}");
    }

    [Theory]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Avif)]
    [InlineData(MagickFormat.Bmp)]
    [InlineData(MagickFormat.Gif)]
    public void AlphaCheckerRoundTrips(MagickFormat format)
    {
        using var source = AlphaChecker(binary: format == MagickFormat.Gif);
        Configure(source, format, lossless: format == MagickFormat.WebP);
        // BMP V4 explicitly supports an alpha mask; old BMP readers may not.
        if (format == MagickFormat.Bmp)
            source.Settings.SetDefine(MagickFormat.Bmp, "format", "bmp4");
        var bytes = source.ToByteArray(format);
        AssertSignature(bytes, format);
        using var decoded = new MagickImage(bytes);
        AssertDimensions(decoded);
        using var expectedPixels = source.GetPixels();
        using var actualPixels = decoded.GetPixels();
        var expected = expectedPixels.ToByteArray(PixelMapping.RGBA)!;
        var actual = actualPixels.ToByteArray(PixelMapping.RGBA)!;
        var alphaErrors = Enumerable.Range(0, (int)(Width * Height))
            .Select(i => Math.Abs(expected[i * 4 + 3] - actual[i * 4 + 3])).ToArray();
        Record($"alpha-{format}", new { Format = format.ToString(), decoded.HasAlpha,
            BinaryAlpha = format == MagickFormat.Gif, MaximumAlphaError = alphaErrors.Max(),
            EncodedBytes = bytes.Length });
        Assert.True(decoded.HasAlpha, $"{format}: alpha channel missing");
        Assert.InRange(alphaErrors.Max(), 0, format == MagickFormat.Avif ? 1 : 0);
    }

    [Fact]
    public void SixteenBitPngPreservesValuesBetweenEightBitSteps()
    {
        ushort[] samples = [0, 1, 255, 256, 257, 258, 1000, 32767, 32768, 65534, 65535];
        var rgb = samples.SelectMany(v => new ushort[] { v, v, v }).ToArray();
        using var source = new MagickImage();
        source.ReadPixels(rgb, new PixelReadSettings((uint)samples.Length, 1, StorageType.Quantum, PixelMapping.RGB));
        source.Depth = 16;
        source.Settings.SetDefine(MagickFormat.Png, "bit-depth", 16);
        source.Settings.SetDefine(MagickFormat.Png, "color-type", 2);
        var bytes = source.ToByteArray(MagickFormat.Png);
        Assert.Equal(16, bytes[24]); // IHDR bit depth, independently of decoded metadata.
        using var decoded = new MagickImage(bytes);
        using var pixels = decoded.GetPixels();
        var actual = pixels.ToShortArray(PixelMapping.RGB)!;
        Record("png16", new { QuantumDepth = Quantum.Depth, Samples = samples,
            DecodedRgb = actual, PixelCacheBytesPerRgbaPixel = 4 * sizeof(ushort) });
        Assert.Equal(rgb, actual);
    }

    [Fact]
    public void AnimatedGifPreservesFramesPixelsTimingDisposalAndLoopCount()
    {
        uint[] delays = [7, 13, 29];
        using var frames = new MagickImageCollection();
        for (var i = 0; i < delays.Length; i++)
        {
            var frame = AlphaChecker(binary: true, phase: i);
            frame.AnimationDelay = delays[i];
            frame.AnimationTicksPerSecond = 100;
            frame.AnimationIterations = 3;
            frame.GifDisposeMethod = GifDisposeMethod.Background;
            frames.Add(frame);
        }
        var bytes = frames.ToByteArray(MagickFormat.Gif);
        AssertSignature(bytes, MagickFormat.Gif);
        using var decoded = new MagickImageCollection(bytes);
        Assert.Equal(3, decoded.Count);
        var disposal = decoded.Select(f => f.GifDisposeMethod.ToString()).ToArray();
        Record("gif-animation", new { Frames = decoded.Count,
            Delays = decoded.Select(f => f.AnimationDelay).ToArray(), Disposal = disposal,
            Iterations = decoded[0].AnimationIterations, Ticks = decoded[0].AnimationTicksPerSecond });
        for (var i = 0; i < decoded.Count; i++)
        {
            AssertDimensions(decoded[i]);
            Assert.Equal(delays[i], decoded[i].AnimationDelay);
            Assert.Equal(100, decoded[i].AnimationTicksPerSecond);
            Assert.Equal(GifDisposeMethod.Background, decoded[i].GifDisposeMethod);
            using var expectedPixels = frames[i].GetPixels();
            using var actualPixels = decoded[i].GetPixels();
            Assert.Equal(expectedPixels.ToByteArray(PixelMapping.RGBA), actualPixels.ToByteArray(PixelMapping.RGBA));
        }
        Assert.Equal(3U, decoded[0].AnimationIterations);
    }

    [Fact]
    public void EmptyInputProducesManagedExceptions()
    {
        var emptyBytesException = Xunit.Record.Exception(() => { using var image = new MagickImage(Array.Empty<byte>()); });
        Assert.IsType<ArgumentException>(emptyBytesException);
        WithTempFile([], ".png", path =>
        {
            var fileException = Xunit.Record.Exception(() => { using var image = new MagickImage(path); });
            var classified = Assert.IsAssignableFrom<MagickException>(fileException);
            Record("empty", new { ByteArrayException = emptyBytesException.GetType().Name,
                EmptyFileException = classified.GetType().Name });
        });
    }

    [Theory]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.WebP)]
    [InlineData(MagickFormat.Avif)]
    [InlineData(MagickFormat.Bmp)]
    [InlineData(MagickFormat.Gif)]
    public void SeverelyTruncatedFilesThrowWithoutCrashing(MagickFormat format)
    {
        using var source = ColorPattern();
        var bytes = source.ToByteArray(format);
        // Keep only the identifying header, remove dimensions/pixel payload.
        var headerLength = format == MagickFormat.Avif ? 24 : format == MagickFormat.Png ? 8 : 6;
        WithTempFile(bytes[..headerLength], $".{format.ToString().ToLowerInvariant()}", path =>
        {
            var exception = Xunit.Record.Exception(() => { using var image = new MagickImage(path); });
            var classified = Assert.IsAssignableFrom<MagickException>(exception);
            Record($"truncated-{format}", new { Format = format.ToString(), HeaderBytes = headerLength,
                Exception = classified.GetType().Name });
        });
    }

    [Fact]
    public void ContentSignatureWinsOverMisleadingFileExtension()
    {
        using var source = ColorPattern();
        WithTempFile(source.ToByteArray(MagickFormat.Png), ".jpg", path =>
        {
            using var decoded = new MagickImage(path);
            Assert.Equal(MagickFormat.Png, decoded.Format);
            AssertDimensions(decoded);
            Record("mismatched-extension", new { Extension = ".jpg", DetectedFormat = decoded.Format.ToString() });
        });
    }

    private static MagickImage ColorPattern()
    {
        byte[][] colors = [[32, 32, 32], [224, 224, 224], [192, 64, 64], [64, 192, 64],
            [64, 64, 192], [192, 192, 64], [64, 192, 192], [192, 64, 192]];
        var pixels = new byte[Width * Height * 3];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
            colors[(y / 16 * 4 + x / 16) % colors.Length].CopyTo(pixels, (y * (int)Width + x) * 3);
        var image = new MagickImage(pixels, new PixelReadSettings(Width, Height, StorageType.Char, PixelMapping.RGB));
        image.ColorSpace = ColorSpace.sRGB;
        return image;
    }

    private static MagickImage AlphaChecker(bool binary, int phase = 0)
    {
        var pixels = new byte[Width * Height * 4];
        byte[] alpha = binary ? [0, 255] : [0, 64, 128, 255];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var offset = (y * (int)Width + x) * 4;
            pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = 128;
            pixels[offset + 3] = alpha[(x / 8 + y / 8 + phase) % alpha.Length];
        }
        var image = new MagickImage(pixels, new PixelReadSettings(Width, Height, StorageType.Char, PixelMapping.RGBA));
        image.ColorSpace = ColorSpace.sRGB;
        return image;
    }

    private static void Configure(MagickImage image, MagickFormat format, bool lossless)
    {
        image.Quality = format == MagickFormat.WebP && !lossless ? 90U : 100U;
        if (format == MagickFormat.WebP)
            image.Settings.SetDefine(format, "lossless", lossless);
        if (format == MagickFormat.Jpeg)
            image.Settings.SetDefine(format, "sampling-factor", "4:4:4");
        if (format == MagickFormat.Avif)
            image.Settings.SetDefine(MagickFormat.Heic, "chroma", "444");
    }

    private static void AssertDimensions(IMagickImage image)
    {
        Assert.Equal(Width, image.Width);
        Assert.Equal(Height, image.Height);
    }

    private static void AssertSignature(byte[] bytes, MagickFormat format)
    {
        Assert.True(bytes.Length > 32);
        switch (format)
        {
            case MagickFormat.Jpeg: Assert.True(bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 0xff, 0xd8, 0xff })); break;
            case MagickFormat.Png: Assert.True(bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })); break;
            case MagickFormat.WebP:
                Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
                Assert.Equal("WEBP", Encoding.ASCII.GetString(bytes, 8, 4)); break;
            case MagickFormat.Avif:
                Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));
                Assert.Contains("avif", Encoding.ASCII.GetString(bytes, 8, Math.Min(40, bytes.Length - 8))); break;
            case MagickFormat.Bmp: Assert.Equal("BM", Encoding.ASCII.GetString(bytes, 0, 2)); break;
            case MagickFormat.Gif: Assert.Contains(Encoding.ASCII.GetString(bytes, 0, 6), new[] { "GIF87a", "GIF89a" }); break;
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private void Record(string name, object result)
    {
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        output.WriteLine($"{name}: {json}");
        var directory = Environment.GetEnvironmentVariable("PICVIUM_CODEC_REPORT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(directory))
            return;
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".json"), json + Environment.NewLine);
    }

    private static void WithTempFile(byte[] bytes, string extension, Action<string> action)
    {
        var path = Path.Combine(Path.GetTempPath(), $"picvium-codec-{Guid.NewGuid():N}{extension}");
        try
        {
            File.WriteAllBytes(path, bytes);
            action(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
