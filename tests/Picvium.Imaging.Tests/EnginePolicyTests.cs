using System.Text;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

// The engine security policy (T1-FMT-B1, D-029) measured through the native library. Collections run one at a
// time (xunit.runner.json), so tests that lower a global limit briefly cannot disturb other tests.
public sealed class EnginePolicyTests : IDisposable
{
    private const string Pdf = "%PDF-1.4\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
        "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
        "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 64 48] >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n";
    private const string Eps = "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 64 48\n0 0 64 48 rectfill\nshowpage\n%%EOF\n";

    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-policy-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void PolicyLimitsAreLoadedIntoTheEngine()
    {
        Assert.Equal(65_535UL, ResourceLimits.Width);
        Assert.Equal(65_535UL, ResourceLimits.Height);
        Assert.Equal(400_000_000UL, ResourceLimits.Area);
        Assert.Equal(2UL << 30, ResourceLimits.Memory);
        Assert.Equal(16UL << 30, ResourceLimits.Disk);
        Assert.Equal(10_000UL, ResourceLimits.ListLength);
        Assert.Equal(120UL, ResourceLimits.Time);
    }

    [Fact]
    public void ConfigurationDeniesByDefaultAndHasNoExternalCommands()
    {
        var policy = File.ReadAllText(Path.Combine(ImagingEngine.ConfigurationDirectory, "policy.xml"));
        Assert.Contains("<policy domain=\"delegate\" rights=\"none\" pattern=\"*\"/>", policy);
        Assert.Contains("<policy domain=\"filter\" rights=\"none\" pattern=\"*\"/>", policy);
        Assert.Contains("<policy domain=\"path\" rights=\"none\" pattern=\"@*\"/>", policy);
        Assert.Contains("<policy domain=\"coder\" rights=\"none\" pattern=\"*\"/>", policy);
        var delegates = File.ReadAllText(Path.Combine(ImagingEngine.ConfigurationDirectory, "delegates.xml"));
        Assert.DoesNotContain("<delegate ", delegates);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), ImagingEngine.TemporaryDirectory);
    }

    public static TheoryData<MagickFormat, string> DeniedCoders => new()
    {
        { MagickFormat.Pdf, Pdf },
        { MagickFormat.Eps, Eps },
        { MagickFormat.Ps, Eps },
        { MagickFormat.Svg, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"4\" height=\"4\"/>" },
        { MagickFormat.Mvg, "viewbox 0 0 4 4 fill red rectangle 0,0 3,3" },
        { MagickFormat.Msl, "<?xml version=\"1.0\"?><image><read filename=\"x.png\"/></image>" },
        { MagickFormat.Txt, "# ImageMagick pixel enumeration: 1,1,255,srgb\n0,0: (255,0,0)\n" },
        { MagickFormat.Html, "<html></html>" },
        { MagickFormat.Https, "//example.invalid/a.png" },
    };

    [Theory]
    [MemberData(nameof(DeniedCoders))]
    public void CodersOutsideTheAllowListAreDeniedEvenWhenNamed(MagickFormat format, string content)
    {
        var bytes = Encoding.ASCII.GetBytes(content);
        var error = Assert.ThrowsAny<MagickException>(() =>
        {
            using var image = new MagickImage(bytes, new MagickReadSettings { Format = format });
        });
        Assert.IsType<MagickPolicyErrorException>(error);
        Assert.Contains("not authorized", error.Message);
        // Denied before any delegate: Ghostscript (missing here, AGPL anyway) is never looked up or started.
        Assert.DoesNotContain("gswin", error.Message);
        Assert.DoesNotContain("FailedToExecuteCommand", error.Message);
    }

    [Fact]
    public void AutoDetectionCannotReachADeniedCoder()
    {
        Assert.IsType<MagickPolicyErrorException>(Assert.ThrowsAny<MagickException>(() =>
        {
            using var image = new MagickImage(Encoding.ASCII.GetBytes(Pdf));
        }));
        // The engine's solid-colour canvas ("xc:") is a coder too.
        Assert.IsType<MagickPolicyErrorException>(Assert.ThrowsAny<MagickException>(() =>
        {
            using var image = new MagickImage(MagickColors.Red, 1, 1);
        }));
    }

    [Fact]
    public void IndirectFileListIsNotRead()
    {
        // "@list" names a file of file names; the engine would read it as TXT, which is denied.
        var target = Path.Combine(_folder, "target.png");
        using (var source = TestImages.Solid(1, 2, 3, 2, 2))
            source.Write(target, MagickFormat.Png);
        var list = Path.Combine(_folder, "list.txt");
        File.WriteAllText(list, target);
        Assert.IsType<MagickPolicyErrorException>(Assert.ThrowsAny<MagickException>(() =>
        {
            using var images = new MagickImageCollection("@" + list);
        }));
    }

    [Fact]
    public void EngineRejectsImagesWiderThanThePolicy()
    {
        // WBMP: header + 1-bit rows. The engine wants more data than the 8 KiB of rows before it allocates
        // (without the policy it then decodes 65 536 x 1), so 64 KiB are supplied.
        byte[] header = [0, 0, 0x84, 0x80, 0x00, 0x01];
        var bytes = header.Concat(new byte[65_536]).ToArray();
        var error = Assert.ThrowsAny<MagickException>(() =>
        {
            using var image = new MagickImage(bytes, new MagickReadSettings { Format = MagickFormat.Wbmp });
        });
        Assert.Contains("width or height exceeds limit", error.Message);

        var path = Path.Combine(_folder, "wide.wbmp");
        File.WriteAllBytes(path, bytes);
        Assert.Equal(ImageDecodeFailure.TooLarge,
            Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
    }

    [Fact]
    public void FrameCountAboveTheListLimitIsRejectedButTheFirstFrameStillOpens()
    {
        var bytes = GifWithFrames((int)EngineSecurityPolicy.ListLength + 1);
        Assert.IsType<MagickResourceLimitErrorException>(Assert.ThrowsAny<MagickException>(() =>
        {
            using var images = new MagickImageCollection(bytes, new MagickReadSettings { Format = MagickFormat.Gif });
        }));

        var path = Path.Combine(_folder, "many-frames.gif");
        File.WriteAllBytes(path, bytes);
        using var decoded = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(new ImagePixelSize(1, 1), decoded.Size);
    }

    [Fact]
    public void TimeLimitCountsFromEachImageNotFromProcessStart()
    {
        using var source = TestImages.Quadrants(64, 48);
        var png = source.ToByteArray(MagickFormat.Png);
        ResourceLimits.Time = 1;
        try
        {
            using var image = new MagickImage(png, new MagickReadSettings { Format = MagickFormat.Png });
            Thread.Sleep(2_100);
            var error = Assert.ThrowsAny<MagickException>(() => image.Resize(32, 24));
            Assert.IsType<MagickResourceLimitErrorException>(error);
            Assert.Contains("time limit exceeded", error.Message);

            // A new image gets a new deadline although the process has run longer than the limit.
            using var fresh = new MagickImage(png, new MagickReadSettings { Format = MagickFormat.Png });
            fresh.Resize(32, 24);
        }
        finally
        {
            ResourceLimits.Time = EngineSecurityPolicy.TimeSeconds;
        }
        Assert.Equal(EngineSecurityPolicy.TimeSeconds, ResourceLimits.Time);
    }

    [Fact]
    public void PixelCacheBeyondTheMemoryLimitGoesToTheAppTemporaryDirectory()
    {
        using var source = TestImages.Quadrants(1000, 1000);
        var png = source.ToByteArray(MagickFormat.Png);
        int CacheFiles() => Directory.GetFiles(ImagingEngine.TemporaryDirectory, "magick-*").Length;
        var before = CacheFiles();
        ResourceLimits.Memory = 1UL << 20;
        try
        {
            using (var image = new MagickImage(png, new MagickReadSettings { Format = MagickFormat.Png }))
            {
                Assert.True(CacheFiles() > before, "expected a disk/map pixel cache file in the app temporary folder");
                using var pixels = image.GetPixels();
                Assert.Equal([255, 0, 0], pixels.GetPixel(10, 10).ToColor()!.ToByteArray()[..3]);
            }
            Assert.Equal(before, CacheFiles());
        }
        finally
        {
            ResourceLimits.Memory = EngineSecurityPolicy.MemoryBytes;
        }
        Assert.Equal(EngineSecurityPolicy.MemoryBytes, ResourceLimits.Memory);
    }

    // Minimal GIF: 1x1 screen, 2-colour table, N image descriptors with LZW data for one pixel of index 0.
    private static byte[] GifWithFrames(int frames)
    {
        var gif = new List<byte>(frames * 15 + 32);
        gif.AddRange("GIF89a"u8.ToArray());
        gif.AddRange([1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255]);
        byte[] frame = [0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0];
        for (var i = 0; i < frames; i++)
            gif.AddRange(frame);
        gif.Add(0x3B);
        return [.. gif];
    }
}
