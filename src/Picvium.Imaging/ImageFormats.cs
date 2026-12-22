using System.Buffers.Binary;
using System.Xml;
using Picvium.Imaging.Platform;
using ImageMagick;

namespace Picvium.Imaging;

/// <summary>How the displayed image is chosen from a file that can hold several images.</summary>
internal enum FrameSelection
{
    /// <summary>First frame or page. For PSD/PSB this is the merged composite.</summary>
    First,
    /// <summary>First animation frame placed on its logical screen (GIF).</summary>
    FirstOnCanvas,
    /// <summary>The entry with the most pixels (ICO, CUR).</summary>
    LargestEntry,
}

public sealed class ImageFormatInfo
{
    internal ImageFormatInfo(ImageFileFormat format, string name, MagickFormat coder, FrameSelection frames,
        string[] extensions, string[] mimeTypes, bool hasPages = false, bool isVector = false, bool windowsOnly = false)
    {
        HasPages = hasPages;
        IsVector = isVector;
        WindowsOnly = windowsOnly;
        Format = format;
        Name = name;
        Coder = coder;
        Frames = frames;
        Extensions = extensions;
        MimeTypes = mimeTypes;
    }

    public ImageFileFormat Format { get; }

    public string Name { get; }

    /// <summary>Lower-case extensions without the dot. They are only hints; see <see cref="ImageFormats.Detect"/>.</summary>
    public IReadOnlyList<string> Extensions { get; }

    public IReadOnlyList<string> MimeTypes { get; }

    /// <summary>The engine coder named explicitly for every read; also the policy allow list.</summary>
    internal MagickFormat Coder { get; }

    internal FrameSelection Frames { get; }

    /// <summary>The file can hold several pages or entries the viewer can step through (TIFF, DCX, ICO, CUR).</summary>
    public bool HasPages { get; }
    public bool IsVector { get; }
    internal bool WindowsOnly { get; }
    public bool IsAvailable => Format switch
    {
        ImageFileFormat.SigmaX3f => RawNative.IsAvailable,
        ImageFileFormat.GoProGpr => Raw.GprDecoder.IsAvailable,
        ImageFileFormat.Pdf => PdfNative.IsAvailable,
        _ => !WindowsOnly || VectorPlatform.IsWindows,
    };
}

/// <summary>Registry of openable formats and content-based format detection (FORMAT_SUPPORT_SCOPE.md, D-029).</summary>
public static class ImageFormats
{
    /// <summary>Bytes needed by <see cref="Detect"/> (PICT keeps its version opcode after a 512-byte header).</summary>
    public const int HeaderLength = 1024;

    private static readonly ImageFormatInfo[] Formats =
    [
        new(ImageFileFormat.Jpeg, "JPEG", MagickFormat.Jpeg, FrameSelection.First, ["jpg", "jpeg", "jpe", "jfif"], ["image/jpeg"]),
        new(ImageFileFormat.Png, "PNG", MagickFormat.Png, FrameSelection.First, ["png"], ["image/png"]),
        new(ImageFileFormat.Bmp, "BMP", MagickFormat.Bmp, FrameSelection.First, ["bmp", "dib", "rle"], ["image/bmp"]),
        new(ImageFileFormat.Gif, "GIF", MagickFormat.Gif, FrameSelection.FirstOnCanvas, ["gif"], ["image/gif"]),
        new(ImageFileFormat.Tiff, "TIFF", MagickFormat.Tiff, FrameSelection.First, ["tif", "tiff"], ["image/tiff"], hasPages: true),
        // The engine composes animated WebP frames on the full canvas itself (FirstOnCanvas is not needed).
        new(ImageFileFormat.WebP, "WebP", MagickFormat.WebP, FrameSelection.First, ["webp"], ["image/webp"]),
        new(ImageFileFormat.Avif, "AVIF", MagickFormat.Avif, FrameSelection.First, ["avif"], ["image/avif"]),
        new(ImageFileFormat.Heic, "HEIC/HEIF", MagickFormat.Heic, FrameSelection.First, ["heic", "heif", "hif"],
            ["image/heic", "image/heif"]),
        new(ImageFileFormat.JpegXl, "JPEG XL", MagickFormat.Jxl, FrameSelection.First, ["jxl"], ["image/jxl"]),
        new(ImageFileFormat.Jpeg2000, "JPEG 2000", MagickFormat.Jp2, FrameSelection.First, ["jp2"], ["image/jp2"]),
        new(ImageFileFormat.Jpeg2000Codestream, "JPEG 2000 Codestream", MagickFormat.J2k, FrameSelection.First,
            ["j2k", "j2c", "jpc"], []),
        new(ImageFileFormat.Pcx, "PCX", MagickFormat.Pcx, FrameSelection.First, ["pcx"], ["image/vnd.zbrush.pcx", "image/x-pcx"]),
        new(ImageFileFormat.Dcx, "DCX", MagickFormat.Dcx, FrameSelection.First, ["dcx"], [], hasPages: true),
        new(ImageFileFormat.Tga, "TGA", MagickFormat.Tga, FrameSelection.First, ["tga", "icb", "vda", "vst"],
            ["image/x-tga", "image/x-targa"]),
        new(ImageFileFormat.Wbmp, "WBMP", MagickFormat.Wbmp, FrameSelection.First, ["wbmp"], ["image/vnd.wap.wbmp"]),
        new(ImageFileFormat.Psd, "PSD", MagickFormat.Psd, FrameSelection.First, ["psd"], ["image/vnd.adobe.photoshop"]),
        new(ImageFileFormat.Psb, "PSB", MagickFormat.Psb, FrameSelection.First, ["psb"], []),
        new(ImageFileFormat.Pict, "PICT", MagickFormat.Pict, FrameSelection.First, ["pct", "pict"], ["image/x-pict"]),
        new(ImageFileFormat.Ico, "ICO", MagickFormat.Ico, FrameSelection.LargestEntry, ["ico"],
            ["image/vnd.microsoft.icon", "image/x-icon"], hasPages: true),
        new(ImageFileFormat.Cur, "CUR", MagickFormat.Cur, FrameSelection.LargestEntry, ["cur"], [], hasPages: true),
        // No engine coder: the app splits the RIFF container and decodes each frame with the ICO/CUR coders.
        new(ImageFileFormat.Ani, "ANI", MagickFormat.Ico, FrameSelection.First, ["ani"], ["application/x-navi-animation"]),
        // Explicit librsvg renderer: never choose Inkscape or the internal MVG renderer by environment.
        new(ImageFileFormat.Svg, "SVG", MagickFormat.Rsvg, FrameSelection.First, ["svg"], ["image/svg+xml"], isVector: true),
        new(ImageFileFormat.Svgz, "SVGZ", MagickFormat.Rsvg, FrameSelection.First, ["svgz"], [], isVector: true),
        new(ImageFileFormat.Wmf, "WMF", MagickFormat.Wmf, FrameSelection.First, ["wmf"], ["image/wmf"], isVector: true, windowsOnly: true),
        new(ImageFileFormat.Emf, "EMF", MagickFormat.Emf, FrameSelection.First, ["emf"], ["image/emf"], isVector: true, windowsOnly: true),
        new(ImageFileFormat.CameraRaw, "RAW", MagickFormat.Dng, FrameSelection.First,
            ["arw", "cr2", "cr3", "crw", "dcr", "dng", "erf", "fff", "mos", "mrw", "nef", "nrw", "orf", "pef", "raf", "raw", "rw2",
             "rwl", "sr2", "srf", "srw"], ["image/x-adobe-dng"]),
        new(ImageFileFormat.SigmaX3f, "RAW", MagickFormat.Dng, FrameSelection.First, ["x3f"], []),
        new(ImageFileFormat.GoProGpr, "RAW", MagickFormat.Dng, FrameSelection.First, ["gpr"], []),
        // PDFium returns pixels; do not enable the engine's PDF/Ghostscript coder.
        new(ImageFileFormat.Pdf, "PDF", MagickFormat.Png, FrameSelection.First, ["pdf"], ["application/pdf"], hasPages: true, isVector: true),
        new(ImageFileFormat.EpsPreview, "EPS", MagickFormat.Tiff, FrameSelection.First, ["eps", "epsf"], ["application/postscript"]),
    ];

    // Camera RAW names. Verified ones (the CameraRaw entry) open through LibRaw when their own signature matches; the
    // others (CS1...) stay rejected. X3F and GPR use their own signatures and separately verified native decoders.
    private static readonly HashSet<string> RawExtensions =
    [
        "arw", "cr2", "cr3", "crw", "cs1", "dcr", "dng", "erf", "fff", "gpr", "mos", "mrw", "nef", "nrw", "orf",
        "pef", "raf", "raw", "rw2", "rwl", "sr2", "srf", "srw", "x3f",
    ];

    private static readonly HashSet<string> HeifBrands =
        ["heic", "heix", "heim", "heis", "hevc", "hevx", "hevm", "hevs", "mif1", "msf1"];

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];
    private static ReadOnlySpan<byte> Jp2Signature => [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];
    private static ReadOnlySpan<byte> J2kSignature => [0xFF, 0x4F, 0xFF, 0x51];
    private static ReadOnlySpan<byte> JxlContainer => [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A];
    private static ReadOnlySpan<byte> JxlCodestream => [0xFF, 0x0A];
    private static ReadOnlySpan<byte> DcxSignature => [0xB1, 0x68, 0xDE, 0x3A];
    private static ReadOnlySpan<byte> PictVersion2 => [0x00, 0x11, 0x02, 0xFF, 0x0C, 0x00];

    // Checking every backend loads the PDFium and LibRaw native libraries. A single
    // JPEG needs only its own registry entry, not the complete file-picker catalog.
    private static readonly Lazy<IReadOnlyList<ImageFormatInfo>> AvailableFormats =
        new(() => Formats.Where(f => f.IsAvailable).ToArray());
    public static IReadOnlyList<ImageFormatInfo> All => AvailableFormats.Value;

    // PDF, X3F and GPR use separate native decoders. Their placeholder PNG/DNG
    // coders already belong to the engine policy through PNG and CameraRaw.
    internal static IEnumerable<MagickFormat> EngineCoders => Formats
        .Where(f => f.Format is not (ImageFileFormat.Pdf or ImageFileFormat.SigmaX3f or ImageFileFormat.GoProGpr) && f.IsAvailable)
        .Select(f => f.Coder);

    public static ImageFormatInfo Get(ImageFileFormat format) => Formats[(int)format];

    /// <summary>
    /// Identifies the format from the content. Signatures always win over the extension. Only TGA, WBMP, PCX and
    /// PICT, which have no reliable signature, use the extension as a hint, and their header must still validate.
    /// Returns null for anything else, including name clashes such as Radiance HDR or AT&amp;T ICN.
    /// </summary>
    public static ImageFileFormat? Detect(ReadOnlySpan<byte> header, string? extension = null, long? fileLength = null)
    {
        var hint = (extension ?? "").TrimStart('.').ToLowerInvariant();
        if (hint == "x3f" && header.StartsWith("FOVb"u8)) return ImageFileFormat.SigmaX3f;
        // GoPro writes little-endian DNG; the decoder still requires a single VC-5 raw directory.
        if (hint == "gpr" && header.StartsWith("II*\0"u8)) return ImageFileFormat.GoProGpr;
        if (IsVerifiedRaw(header, hint))
            return ImageFileFormat.CameraRaw;
        var format = DetectSignature(header);
        if (format == ImageFileFormat.Tiff && RawExtensions.Contains(hint))
            return null;
        if (format is not null)
            return format;
        return hint switch
        {
            "svg" when LooksLikeXml(header) => ImageFileFormat.Svg,
            "tga" or "icb" or "vda" or "vst" when IsTga(header) => ImageFileFormat.Tga,
            "wbmp" when IsWbmp(header, fileLength) => ImageFileFormat.Wbmp,
            "pcx" when IsPcx(header) => ImageFileFormat.Pcx,
            "pct" or "pict" when IsPict(header) => ImageFileFormat.Pict,
            _ => null,
        };
    }

    private static ImageFileFormat? DetectSignature(ReadOnlySpan<byte> h)
    {
        if (h.StartsWith("%PDF-"u8))
            return ImageFileFormat.Pdf;
        if (h.StartsWith(new byte[] { 0xc5, 0xd0, 0xd3, 0xc6 }))
            return ImageFileFormat.EpsPreview;
        if (h.StartsWith(PngSignature))
            return ImageFileFormat.Png;
        if (h.StartsWith(JpegSignature))
            return ImageFileFormat.Jpeg;
        if (h.StartsWith(new byte[] { 0x1f, 0x8b, 8 }))
            return ImageFileFormat.Svgz; // The decompressed root is checked before handing anything to the engine.
        if (IsSvgHeader(h))
            return ImageFileFormat.Svg;
        if (h.Length >= 44 && BinaryPrimitives.ReadUInt32LittleEndian(h) == 1 && h[40..44].SequenceEqual(" EMF"u8))
            return ImageFileFormat.Emf;
        if (h.StartsWith(new byte[] { 0xd7, 0xcd, 0xc6, 0x9a }) || IsStandardWmf(h))
            return ImageFileFormat.Wmf;
        if (h.StartsWith("GIF87a"u8) || h.StartsWith("GIF89a"u8))
            return ImageFileFormat.Gif;
        if (IsBmp(h))
            return ImageFileFormat.Bmp;
        if (h.StartsWith("II*\0"u8) || h.StartsWith("MM\0*"u8) || h.StartsWith("II+\0"u8) || h.StartsWith("MM\0+"u8))
            return ImageFileFormat.Tiff;
        if (h.Length >= 12 && h.StartsWith("RIFF"u8) && h[8..12].SequenceEqual("WEBP"u8))
            return ImageFileFormat.WebP;
        if (h.Length >= 12 && h.StartsWith("RIFF"u8) && h[8..12].SequenceEqual("ACON"u8))
            return ImageFileFormat.Ani;
        if (DetectIsoBrand(h) is { } heif)
            return heif;
        if (h.StartsWith(JxlContainer) || h.StartsWith(JxlCodestream))
            return ImageFileFormat.JpegXl;
        if (h.StartsWith(Jp2Signature))
            return ImageFileFormat.Jpeg2000;
        if (h.StartsWith(J2kSignature))
            return ImageFileFormat.Jpeg2000Codestream;
        if (h.Length >= 6 && h.StartsWith("8BPS"u8))
        {
            return BinaryPrimitives.ReadUInt16BigEndian(h[4..]) switch
            {
                1 => ImageFileFormat.Psd,
                2 => ImageFileFormat.Psb,
                _ => null,
            };
        }
        if (h.Length >= 8 && h.StartsWith(DcxSignature) && BinaryPrimitives.ReadUInt32LittleEndian(h[4..]) != 0)
            return ImageFileFormat.Dcx;
        return DetectIcon(h);
    }

    /// <summary>A verified RAW extension whose file starts with that camera format's own signature (C1 corpus).</summary>
    private static bool IsVerifiedRaw(ReadOnlySpan<byte> h, string extension)
    {
        var tiff = h.StartsWith("II*\0"u8) || h.StartsWith("MM\0*"u8);
        return extension switch
        {
            "arw" or "cr2" or "dcr" or "dng" or "erf" or "fff" or "mos" or "nef" or "nrw" or "pef" or "sr2" or "srf" or "srw" => tiff,
            "rw2" or "rwl" or "raw" => h.StartsWith("IIU\0"u8),
            "orf" => h.StartsWith("IIRO"u8) || h.StartsWith("IIRS"u8) || h.StartsWith("MMOR"u8),
            "cr3" => h.Length >= 12 && h[4..8].SequenceEqual("ftyp"u8) && h[8..12].SequenceEqual("crx "u8),
            "crw" => h.Length >= 14 && h.StartsWith("II"u8) && h[6..14].SequenceEqual("HEAPCCDR"u8),
            "raf" => h.StartsWith("FUJIFILMCCD-RAW"u8),
            "mrw" => h.StartsWith("\0MRM"u8),
            _ => false,
        };
    }

    private static bool IsStandardWmf(ReadOnlySpan<byte> h) => h.Length >= 18
        && BinaryPrimitives.ReadUInt16LittleEndian(h) is 1 or 2
        && BinaryPrimitives.ReadUInt16LittleEndian(h[2..]) == 9
        && BinaryPrimitives.ReadUInt16LittleEndian(h[4..]) is 0x100 or 0x300;

    private static bool LooksLikeXml(ReadOnlySpan<byte> h)
    {
        if (h.StartsWith(new byte[] { 0xff, 0xfe }) || h.StartsWith(new byte[] { 0xfe, 0xff })) return true;
        if (h.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) h = h[3..];
        foreach (var value in h)
        {
            if (value is 9 or 10 or 13 or 32) continue;
            return value == '<';
        }
        return false;
    }

    private static bool IsSvgHeader(ReadOnlySpan<byte> h)
    {
        if (!LooksLikeXml(h)) return false;
        try
        {
            using var bytes = new MemoryStream(h.ToArray(), writable: false);
            using var xml = XmlReader.Create(bytes, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            xml.MoveToContent();
            return xml.LocalName == "svg" && xml.NamespaceURI is "" or "http://www.w3.org/2000/svg";
        }
        catch (XmlException) { return false; }
    }

    private static bool IsBmp(ReadOnlySpan<byte> h)
        => h.Length >= 18 && h.StartsWith("BM"u8)
            && BinaryPrimitives.ReadUInt32LittleEndian(h[14..]) is 12 or 16 or 40 or 52 or 56 or 64 or 108 or 124;

    // ISO base media file: 'ftyp' box with a major brand, a minor version and compatible brands.
    private static ImageFileFormat? DetectIsoBrand(ReadOnlySpan<byte> h)
    {
        if (h.Length < 16 || !h[4..8].SequenceEqual("ftyp"u8))
            return null;
        var boxSize = BinaryPrimitives.ReadUInt32BigEndian(h);
        if (boxSize < 16)
            return null;
        var end = (int)Math.Min(boxSize, (uint)h.Length);
        var heif = false;
        for (var offset = 8; offset + 4 <= end; offset += 4)
        {
            if (offset == 12)
                continue;
            var brand = System.Text.Encoding.ASCII.GetString(h.Slice(offset, 4));
            if (brand is "avif" or "avis")
                return ImageFileFormat.Avif;
            heif |= HeifBrands.Contains(brand);
        }
        return heif ? ImageFileFormat.Heic : null;
    }

    private static ImageFileFormat? DetectIcon(ReadOnlySpan<byte> h)
    {
        if (h.Length < 22 || h[0] != 0 || h[1] != 0 || h[3] != 0 || h[2] is not (1 or 2))
            return null;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(h[4..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(h[14..]);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(h[18..]);
        // A TGA header (00 00 02 00 00 ...) also starts like a cursor; its "count" is 0.
        if (count == 0 || size == 0 || offset < 6 + 16 * (uint)count)
            return null;
        return h[2] == 1 ? ImageFileFormat.Ico : ImageFileFormat.Cur;
    }

    private static bool IsTga(ReadOnlySpan<byte> h)
    {
        if (h.Length < 18 || h[1] > 1 || h[2] is not (1 or 2 or 3 or 9 or 10 or 11))
            return false;
        var colorMapped = h[2] is 1 or 9;
        if (colorMapped && h[1] != 1)
            return false;
        if (h[1] == 1 && (BinaryPrimitives.ReadUInt16LittleEndian(h[5..]) == 0 || h[7] is not (15 or 16 or 24 or 32)))
            return false;
        return BinaryPrimitives.ReadUInt16LittleEndian(h[12..]) > 0 && BinaryPrimitives.ReadUInt16LittleEndian(h[14..]) > 0
            && h[16] is 8 or 15 or 16 or 24 or 32;
    }

    // Type 0 only: type and fixed header are 0, then width and height as 7-bit multi-byte integers.
    private static bool IsWbmp(ReadOnlySpan<byte> h, long? fileLength)
    {
        if (h.Length < 4 || h[0] != 0 || h[1] != 0)
            return false;
        var position = 2;
        if (!TryReadMultiByte(h, ref position, out var width) || !TryReadMultiByte(h, ref position, out var height)
            || width == 0 || height == 0)
            return false;
        return fileLength is null || fileLength.Value >= position + (width + 7) / 8 * height;
    }

    private static bool TryReadMultiByte(ReadOnlySpan<byte> h, ref int position, out long value)
    {
        value = 0;
        for (var i = 0; i < 4 && position < h.Length; i++)
        {
            var b = h[position++];
            value = (value << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0)
                return true;
        }
        return false;
    }

    private static bool IsPcx(ReadOnlySpan<byte> h)
    {
        if (h.Length < 128 || h[0] != 0x0A || h[1] is not (0 or 2 or 3 or 4 or 5) || h[2] > 1 || h[3] is not (1 or 2 or 4 or 8))
            return false;
        var xMin = BinaryPrimitives.ReadUInt16LittleEndian(h[4..]);
        var yMin = BinaryPrimitives.ReadUInt16LittleEndian(h[6..]);
        var xMax = BinaryPrimitives.ReadUInt16LittleEndian(h[8..]);
        var yMax = BinaryPrimitives.ReadUInt16LittleEndian(h[10..]);
        return xMax >= xMin && yMax >= yMin && h[65] is >= 1 and <= 4;
    }

    // Version 2 picture: version opcode and header opcode after the 512-byte file header. Files without that header
    // fail in the engine (7.1.2-33) and version 1 pictures are not verified yet (FORMAT_SUPPORT_SCOPE.md).
    private static bool IsPict(ReadOnlySpan<byte> h)
        => h.Length >= 528 && h.Slice(522, 6).SequenceEqual(PictVersion2);
}
