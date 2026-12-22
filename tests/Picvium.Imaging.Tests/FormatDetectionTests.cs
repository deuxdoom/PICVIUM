using System.Text;

namespace Picvium.Imaging.Tests;

// Content-based detection and the format registry (T1-FMT-B1, FORMAT_SUPPORT_SCOPE.md "판별 원칙").
public sealed class FormatDetectionTests
{
    public static TheoryData<string, byte[], ImageFileFormat> Signatures => new()
    {
        { "jpeg", [0xFF, 0xD8, 0xFF, 0xE0], ImageFileFormat.Jpeg },
        { "png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], ImageFileFormat.Png },
        { "gif87", Ascii("GIF87a"), ImageFileFormat.Gif },
        { "gif89", Ascii("GIF89a"), ImageFileFormat.Gif },
        { "bmp", Bmp(40), ImageFileFormat.Bmp },
        { "bmp-v5", Bmp(124), ImageFileFormat.Bmp },
        { "bmp-os2", Bmp(12), ImageFileFormat.Bmp },
        { "tiff-le", Ascii("II*\0"), ImageFileFormat.Tiff },
        { "tiff-be", Ascii("MM\0*"), ImageFileFormat.Tiff },
        { "bigtiff", Ascii("II+\0"), ImageFileFormat.Tiff },
        { "webp", Ascii("RIFF\x10\0\0\0WEBPVP8L"), ImageFileFormat.WebP },
        { "avif-major", Ftyp("avif", "mif1", "miaf"), ImageFileFormat.Avif },
        { "avif-compatible", Ftyp("mif1", "avif", "miaf"), ImageFileFormat.Avif },
        { "avif-sequence", Ftyp("avis", "msf1"), ImageFileFormat.Avif },
        { "heic", Ftyp("heic", "mif1", "heic"), ImageFileFormat.Heic },
        { "heif-mif1", Ftyp("mif1", "heic"), ImageFileFormat.Heic },
        { "heif-only-mif1", Ftyp("mif1"), ImageFileFormat.Heic },
        { "jxl-codestream", [0xFF, 0x0A, 0x00], ImageFileFormat.JpegXl },
        { "jxl-container", [0, 0, 0, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A], ImageFileFormat.JpegXl },
        { "jp2", [0, 0, 0, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A], ImageFileFormat.Jpeg2000 },
        { "j2k", [0xFF, 0x4F, 0xFF, 0x51], ImageFileFormat.Jpeg2000Codestream },
        { "psd", [.. Ascii("8BPS"), 0, 1], ImageFileFormat.Psd },
        { "psb", [.. Ascii("8BPS"), 0, 2], ImageFileFormat.Psb },
        { "dcx", [0xB1, 0x68, 0xDE, 0x3A, 12, 0, 0, 0], ImageFileFormat.Dcx },
        { "ico", Icon(1, 1), ImageFileFormat.Ico },
        { "cur", Icon(2, 1), ImageFileFormat.Cur },
        { "svg", Ascii("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), ImageFileFormat.Svg },
    };

    [Theory]
    [MemberData(nameof(Signatures))]
    public void SignatureIdentifiesFormatWhateverTheExtension(string name, byte[] header, ImageFileFormat expected)
    {
        Assert.Equal(expected, ImageFormats.Detect(header));
        Assert.Equal(expected, ImageFormats.Detect(header, ".bin"));
        // A misleading extension of another format, including a hint-only one, does not override the signature.
        Assert.True(expected == ImageFormats.Detect(header, ".tga"), name);
    }

    public static TheoryData<string, byte[], string?> NotDetected => new()
    {
        { "empty", [], null },
        { "short jpeg", [0xFF, 0xD8], ".jpg" },
        { "short png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A], ".png" },
        { "bmp with unknown header size", Bmp(41), ".bmp" },
        { "psd version 3", [.. Ascii("8BPS"), 0, 3], ".psd" },
        { "ico without entries", Icon(1, 0), ".ico" },
        { "mp4 video", Ftyp("isom", "iso2", "mp41"), ".mp4" },
        { "canon cr3 brand without its extension", Ftyp("crx ", "isom"), ".mp4" },
        { "eps (document ticket)", Ascii("%!PS-Adobe-3.0 EPSF-3.0\n"), ".eps" },
        // Name clashes: the engine maps HDR to Radiance and ICN to Windows icons, neither is the target format.
        { "radiance hdr", Ascii("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n"), ".hdr" },
        { "radiance rgbe", Ascii("#?RGBE\n"), ".hdr" },
        { "at&t icn", [0x00, 0x30, 0x00, 0x30, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], ".icn" },
        { "text named .tga", Ascii("hello, this is not a targa header"), ".tga" },
        { "text named .pcx", Ascii(new string('x', 200)), ".pcx" },
        { "text named .pict", Ascii(new string('x', 600)), ".pict" },
    };

    [Theory]
    [MemberData(nameof(NotDetected))]
    public void UnknownShortOrClashingContentIsNotDetected(string name, byte[] header, string? extension)
        => Assert.True(ImageFormats.Detect(header, extension) is null, name);

    [Theory]
    [InlineData("II*\0", ".nef")]
    [InlineData("MM\0*", ".DNG")]
    [InlineData("II*\0", "cr2")]
    [InlineData("II*\0", ".arw")]
    [InlineData("IIU\0", ".rw2")]
    [InlineData("IIU\0", ".RAW")]
    [InlineData("IIRO", ".orf")]
    [InlineData("MMOR", ".orf")]
    [InlineData("FUJIFILMCCD-RAW 0201", ".raf")]
    [InlineData("\0MRM", ".mrw")]
    [InlineData("II\u001a\0\0\0HEAPCCDR", ".crw")]
    public void VerifiedRawNeedsItsOwnSignatureAndExtension(string signature, string extension)
    {
        Assert.Equal(ImageFileFormat.CameraRaw, ImageFormats.Detect(Ascii(signature + new string(' ', 16)), extension));
        Assert.NotEqual(ImageFileFormat.CameraRaw, ImageFormats.Detect(Ascii(signature + new string(' ', 16)), ".bin"));
    }

    [Fact]
    public void RawNamesDoNotOverrideOtherSignaturesAndUnverifiedRawStaysRejected()
    {
        Assert.Equal(ImageFileFormat.CameraRaw, ImageFormats.Detect(Ftyp("crx ", "isom"), ".cr3"));
        Assert.Equal(ImageFileFormat.Jpeg, ImageFormats.Detect([0xFF, 0xD8, 0xFF, 0xE0], ".nef")); // signature wins
        Assert.Equal(ImageFileFormat.Tiff, ImageFormats.Detect(Ascii("II*\0"), ".tif"));
        Assert.Equal(ImageFileFormat.Tiff, ImageFormats.Detect(Ascii("MM\0*"), ".jpg"));
        Assert.Equal(ImageFileFormat.GoProGpr, ImageFormats.Detect(Ascii("II*\0"), ".gpr")); // C3c decoder; CS1 failed in C1
        Assert.Null(ImageFormats.Detect(Ascii("II*\0"), ".cs1"));
        Assert.Equal(ImageFileFormat.SigmaX3f, ImageFormats.Detect(Ascii("FOVb"), ".x3f"));
        Assert.Null(ImageFormats.Detect(Ascii("FOVb"), ".bin"));
        Assert.Null(ImageFormats.Detect(Ascii("IIU\0"), ".orf")); // another camera's signature
    }

    [Fact]
    public void TgaNeedsItsExtensionAndAValidHeader()
    {
        // Type 2, 24 bpp, 16x8: starts with 00 00 02 00 like a cursor header, but declares no cursor entries.
        byte[] tga = [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 16, 0, 8, 0, 24, 0, .. new byte[16 * 8 * 3]];
        Assert.Equal(ImageFileFormat.Tga, ImageFormats.Detect(tga, ".tga"));
        Assert.Equal(ImageFileFormat.Tga, ImageFormats.Detect(tga, ".VST"));
        Assert.Null(ImageFormats.Detect(tga));
        Assert.Null(ImageFormats.Detect(tga, ".bin"));

        byte[] colorMappedWithoutMap = [0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 16, 0, 8, 0, 8, 0];
        byte[] zeroWidth = [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 8, 0, 24, 0];
        byte[] oddDepth = [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 16, 0, 8, 0, 7, 0];
        Assert.Null(ImageFormats.Detect(colorMappedWithoutMap, ".tga"));
        Assert.Null(ImageFormats.Detect(zeroWidth, ".tga"));
        Assert.Null(ImageFormats.Detect(oddDepth, ".tga"));
    }

    [Fact]
    public void WbmpNeedsItsExtensionAndConsistentLength()
    {
        byte[] wbmp = [0, 0, 16, 2, 0xFF, 0x00, 0x0F, 0xF0];
        Assert.Equal(ImageFileFormat.Wbmp, ImageFormats.Detect(wbmp, ".wbmp", wbmp.Length));
        Assert.Null(ImageFormats.Detect(wbmp, ".wbmp", wbmp.Length - 1));
        Assert.Null(ImageFormats.Detect(wbmp, ".bin", wbmp.Length));
        Assert.Null(ImageFormats.Detect([0, 0x80, 16, 2], ".wbmp"));
        Assert.Null(ImageFormats.Detect([0, 0, 0, 2], ".wbmp"));
    }

    [Theory]
    [InlineData("pillow.pcx", ".pcx", ImageFileFormat.Pcx)]
    [InlineData("hand.pict", ".pict", ImageFileFormat.Pict)]
    [InlineData("hand.pict", ".pct", ImageFileFormat.Pict)]
    [InlineData("hand.tga", ".icb", ImageFileFormat.Tga)]
    [InlineData("hand.wbmp", ".wbmp", ImageFileFormat.Wbmp)]
    public void HintOnlyFormatsNeedTheirExtension(string fixture, string extension, ImageFileFormat expected)
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath(fixture));
        var header = bytes.AsSpan(0, Math.Min(bytes.Length, ImageFormats.HeaderLength));
        Assert.Equal(expected, ImageFormats.Detect(header, extension, bytes.Length));
        Assert.Null(ImageFormats.Detect(header, ".dat", bytes.Length));
    }

    [Fact]
    public void PictWithoutTheFileHeaderIsNotDetected()
    {
        // The engine (7.1.2-33) rejects such files ("improper image header"), so they are not offered.
        var bytes = File.ReadAllBytes(TestImages.FixturePath("hand.pict"))[512..];
        Assert.Null(ImageFormats.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, 1024)), ".pict"));
    }

    [Fact]
    public void RegistryIsIndexedByFormatAndExtensionsAreUnique()
    {
        foreach (var format in Enum.GetValues<ImageFileFormat>())
            Assert.Equal(format, ImageFormats.Get(format).Format);
        Assert.All(ImageFormats.All, info => Assert.True(info.IsAvailable));
        Assert.Equal(ImageFormats.All.Count, ImageFormats.All.Select(info => info.Format).Distinct().Count());
        var extensions = ImageFormats.All.SelectMany(f => f.Extensions).ToArray();
        Assert.Equal(extensions.Length, extensions.Distinct().Count());
        Assert.All(extensions, e => Assert.Matches("^[a-z0-9]+$", e));
    }

    [Fact]
    public void PolicyAllowsExactlyTheRegistryCoders()
    {
        string[] expected = ["AVIF", "BMP", "CUR", "DCX", "DNG", "GIF", "HEIC", "ICO", "J2K", "JP2", "JPEG", "JXL", "PCX", "PICT", "PNG",
            "PSB", "PSD", "RSVG", "TGA", "TIFF", "WBMP", "WEBP"];
        if (Picvium.Imaging.Platform.VectorPlatform.IsWindows) expected = [.. expected, "EMF", "WMF"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), EngineSecurityPolicy.AllowedCoders);
    }

    private static byte[] Ascii(string text) => Encoding.Latin1.GetBytes(text);

    private static byte[] Bmp(int dibHeaderSize)
    {
        var header = new byte[54];
        header[0] = (byte)'B';
        header[1] = (byte)'M';
        BitConverter.GetBytes(dibHeaderSize).CopyTo(header, 14);
        return header;
    }

    private static byte[] Ftyp(string major, params string[] compatible)
    {
        var size = 16 + 4 * compatible.Length;
        var box = new List<byte> { 0, 0, 0, (byte)size };
        box.AddRange(Ascii("ftyp" + major + "\0\0\0\0" + string.Concat(compatible)));
        box.AddRange(new byte[16]);
        return [.. box];
    }

    private static byte[] Icon(byte type, byte count)
    {
        var header = new byte[22 + 40];
        header[2] = type;
        header[4] = count;
        header[6] = header[7] = 16;
        header[14] = 40;
        header[18] = 22;
        return header;
    }
}
