using System.IO.Compression;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Picvium.Core.Imaging;
using Picvium.Imaging.Vector;
using ImageMagick;

namespace Picvium.Imaging.Tests;

public sealed class VectorDecodeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-vector-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);
    private string Write(string content, string name = "vector.svg", Encoding? encoding = null)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content, encoding ?? Encoding.UTF8);
        return path;
    }
    private static string Svg(string content, string attributes = "width='64' height='48'")
        => $"<svg xmlns='http://www.w3.org/2000/svg' {attributes}>{content}</svg>";

    [Theory]
    [InlineData("vector-shapes.svg", ImageFileFormat.Svg)]
    [InlineData("vector-shapes.svgz", ImageFileFormat.Svgz)]
    [InlineData("vector-hand.wmf", ImageFileFormat.Wmf)]
    [InlineData("vector-gdi.emf", ImageFileFormat.Emf)]
    [InlineData("vector-plus.emf", ImageFileFormat.Emf)]
    [InlineData("vector-dual.emf", ImageFileFormat.Emf)]
    [InlineData("vector-effects.svg", ImageFileFormat.Svg)]
    public void IndependentVectorsRenderQuadrantsWithoutChangingSource(string file, ImageFileFormat format)
    {
        var path = TestImages.FixturePath(file);
        if (!ImageFormats.Get(format).IsAvailable)
        {
            Assert.DoesNotContain(ImageFormats.All, f => f.Format == format);
            Assert.Equal(ImageDecodeFailure.UnsupportedFormat, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
            return;
        }
        var before = SHA256.HashData(File.ReadAllBytes(path));
        using var image = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(format, image.Format);
        Assert.InRange(image.Size.Width, 63, 65);
        Assert.InRange(image.Size.Height, 47, 49);
        TestImages.AssertQuadrants(image, 0);
        Assert.Null(image.SourceInfo.BitsPerPixel);
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void EmbeddedPngIsRenderedAndAlphaIsPreserved()
    {
        using var image = ImageDecoder.Decode(TestImages.FixturePath("vector-inline.svg"), CancellationToken.None);
        Assert.Equal([255, 0, 0, 255], TestImages.Rgba(TestImages.CopyOut(image), image.Size.Width, 32, 24));
        using var transparent = ImageDecoder.Decode(Write(Svg("<rect width='20' height='20' fill='red' opacity='.5'/>")), CancellationToken.None);
        var pixels = TestImages.CopyOut(transparent);
        Assert.InRange(TestImages.Rgba(pixels, 64, 8, 8)[3], 127, 128);
        Assert.Equal(0, TestImages.Rgba(pixels, 64, 48, 32)[3]);
    }

    [Fact]
    public void SvgOffsetPatternAndMaskProduceDistinctPixelsAndTransparency()
    {
        var content = Svg("""
            <defs>
              <pattern id='p' patternUnits='userSpaceOnUse' width='16' height='16'>
                <rect width='8' height='16' fill='red'/><rect x='8' width='8' height='16' fill='lime'/>
              </pattern>
              <mask id='m' maskUnits='userSpaceOnUse' x='0' y='0' width='64' height='48'>
                <rect width='64' height='48' fill='white'/><rect x='24' width='16' height='48' fill='black'/>
              </mask>
              <filter id='o' filterUnits='userSpaceOnUse' x='0' y='0' width='64' height='48'><feOffset dx='16' dy='24'/></filter>
            </defs>
            <rect width='64' height='16' fill='url(#p)' mask='url(#m)'/>
            <rect width='8' height='8' fill='blue' filter='url(#o)'/>
            """);
        using var image = ImageDecoder.Decode(Write(content), CancellationToken.None);
        var pixels = TestImages.CopyOut(image);
        Assert.Equal([255, 0, 0, 255], TestImages.Rgba(pixels, 64, 4, 4));
        Assert.Equal([0, 255, 0, 255], TestImages.Rgba(pixels, 64, 12, 4));
        Assert.Equal(0, TestImages.Rgba(pixels, 64, 28, 4)[3]);
        Assert.Equal([0, 0, 255, 255], TestImages.Rgba(pixels, 64, 20, 28));
        Assert.Equal(0, TestImages.Rgba(pixels, 64, 4, 28)[3]);
    }

    [Fact]
    public void TextAndTransformRenderWithALocalFont()
    {
        using var image = ImageDecoder.Decode(Write(Svg("""
            <g transform='translate(64 0) scale(-1 1)'>
              <text x='0' y='32' fill='red' font-family='sans-serif' font-size='24'>ABC</text>
            </g>
            """)), CancellationToken.None);
        var pixels = TestImages.CopyOut(image);
        var redPixels = 0;
        for (var i = 0; i < pixels.Length; i += 4)
            if (pixels[i] == 0 && pixels[i + 1] == 0 && pixels[i + 2] == 255 && pixels[i + 3] > 100) redPixels++;
        Assert.InRange(redPixels, 50, 1500); // Font metrics are platform dependent; blank output is not acceptable.
    }

    [Fact]
    public void UnsupportedTextPathIsReportedInsteadOfSilentlyLosingText()
    {
        var content = Svg("<defs><path id='p' d='M 0 32 H 64'/></defs><text><textPath href='#p'>ABC</textPath></text>");
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat,
            Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write(content), CancellationToken.None)).Failure);
    }

    [Fact]
    public void StandardWmfCanRenderButHasNoPortableIntrinsicCanvas()
    {
        if (!ImageFormats.Get(ImageFileFormat.Wmf).IsAvailable) return;
        var path = Path.Combine(_folder, "standard.wmf");
        // Standard WMF has no placeable frame. Do not invent 64x48 physical pixels from logical extents.
        var bytes = File.ReadAllBytes(TestImages.FixturePath("vector-hand.wmf"))[22..];
        File.WriteAllBytes(path, bytes);
        using var image = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Wmf, image.Format);
        Assert.InRange(image.Size.Width, 1, SvgSource.MaxRasterDimension);
        Assert.InRange(image.Size.Height, 1, SvgSource.MaxRasterDimension);
        TestImages.AssertQuadrants(image, 0);
        Assert.Null(image.SourceInfo.BitsPerPixel);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("viewBox='0 0 64 48'", 64, 48)]
    [InlineData("width='1in' height='.5in'", 96, 48)]
    [InlineData("width='8000' height='4000'", 4096, 2048)]
    public void RasterizationUsesNinetySixDpiAndCapsDimensions(string attributes, int width, int height)
    {
        using var image = ImageDecoder.Decode(Write(Svg("<rect width='100%' height='100%' fill='red'/>", attributes)), CancellationToken.None);
        Assert.Equal(new ImagePixelSize(width, height), image.Size);
    }

    [Fact]
    public void Utf16AndMisleadingExtensionsUseTheXmlRoot()
    {
        var content = Svg("<rect width='64' height='48' fill='red'/>");
        using var image = ImageDecoder.Decode(Write(content, "vector.jpg", Encoding.Unicode), CancellationToken.None);
        Assert.Equal(ImageFileFormat.Svg, image.Format);
        Assert.Equal(ImageDecodeFailure.UnsupportedFormat, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write("<html/>", "not.svg"), CancellationToken.None)).Failure);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<foreignObject><div/></foreignObject>")]
    [InlineData("<rect onload='x()'/>")]
    [InlineData("<image href='file:///image.png'/>")]
    [InlineData("<use href='relative.svg#x'/>")]
    [InlineData("<rect fill='url(https://example.invalid/a)'/>")]
    [InlineData("<style>@import 'remote.css';</style>")]
    [InlineData("<style>.x {fill: u/**/rl(https://example.invalid/a)}</style>")]
    [InlineData("<style>.x {fill: u\\72l(remote.svg)}</style>")]
    [InlineData("<style>svg {width:100000px}</style>")]
    [InlineData("<image href='data:image/svg+xml;base64,PHN2Zy8+'/>")]
    public void ActiveContentAndExternalResourcePathsAreBlocked(string content)
        => Assert.Equal(ImageDecodeFailure.Blocked, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write(Svg(content)), CancellationToken.None)).Failure);

    [Theory]
    [InlineData("inkscape")]
    [InlineData("doctype")]
    [InlineData("doctype-utf16")]
    [InlineData("link")]
    [InlineData("packet")]
    public void DrawingProgramDocumentsRenderWithoutTheirEditorData(string program)
    {
        const string drawing = "<rect width='64' height='48' fill='red'/>";
        const string type = "<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://127.0.0.1:9/never[read].dtd\">\n";
        var content = program switch
        {
            "inkscape" => Svg("""
                <sodipodi:namedview id='base' pagecolor='#ffffff'><inkscape:grid type='xygrid'/></sodipodi:namedview>
                <defs><inkscape:path-effect id='effect' effect='spiro'/></defs>
                <g inkscape:label='Layer 1' inkscape:groupmode='layer' sodipodi:onload='x'>
                """ + drawing + "</g>", "width='64' height='48' inkscape:version='1.3' sodipodi:docname='a.svg' "
                + "xmlns:inkscape='http://www.inkscape.org/namespaces/inkscape' xmlns:sodipodi='http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd'"),
            "link" => Svg("<g id='top'><a xmlns:xlink='http://www.w3.org/1999/xlink' xlink:href='https://example.invalid/'>" + drawing
                + "</a><a href='#top'><title>top</title></a></g>"),
            "packet" => Svg("<metadata><?xpacket begin='' id='W5M0'?><x:xmpmeta xmlns:x='adobe:ns:meta/'/><?xpacket end='w'?></metadata>" + drawing),
            _ => "<?xml version=\"1.0\"?>\n<!-- Generator -->\n" + type + Svg(drawing),
        };
        // The wrong extension also proves that the content is recognised as SVG.
        var path = Write(content, "drawing.dat", program == "doctype-utf16" ? Encoding.Unicode : null);
        using var image = ImageDecoder.Decode(path, CancellationToken.None);
        Assert.Equal(ImageFileFormat.Svg, image.Format);
        Assert.Equal(new ImagePixelSize(64, 48), image.Size);
        Assert.Equal([255, 0, 0, 255], TestImages.Rgba(TestImages.CopyOut(image), 64, 32, 24));
    }

    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY x 'text'>]>", "")]
    [InlineData("<!-- <!DOCTYPE svg> --><!DOCTYPE svg PUBLIC 'a' 'b' [<!ATTLIST rect fill CDATA 'red'>]>", "")]
    [InlineData("<!DOCTYPE svg PUBLIC 'a' 'b'>", "<text>&undeclared;</text>")]
    [InlineData("<?xml-stylesheet href='http://127.0.0.1:9/a.css'?>", "")]
    public void DeclarationsThatCouldChangeThePictureAreBlocked(string prolog, string content)
        => Assert.Equal(ImageDecodeFailure.Blocked, Assert.Throws<ImageDecodeException>(()
            => ImageDecoder.Decode(Write(prolog + Svg(content)), CancellationToken.None)).Failure);

    [Fact]
    public void ExternalFileAndHttpAreNeverFetched()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var path = Write(Svg($"<image href='http://127.0.0.1:{port}/image.png'/>"));
        Assert.Equal(ImageDecodeFailure.Blocked, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
        Assert.False(server.Pending());
        var doctype = $"<!DOCTYPE svg [<!ENTITY x SYSTEM 'http://127.0.0.1:{port}/external'>]>";
        Assert.Equal(ImageDecodeFailure.Blocked, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write(doctype + Svg("<text>&x;</text>")), CancellationToken.None)).Failure);
        Assert.False(server.Pending());
    }

    [Fact]
    public void ZipBombAndRecursiveUseAreRejectedBeforeRendering()
    {
        var path = Path.Combine(_folder, "bomb.svgz");
        using (var file = File.Create(path))
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
        {
            var block = new byte[8192];
            for (var i = 0; i <= SvgSource.MaxBytes / block.Length; i++) zip.Write(block);
        }
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
        Assert.Equal(ImageDecodeFailure.Blocked, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write(Svg("<g id='x'><use href='#x'/></g>")), CancellationToken.None)).Failure);
        var defs = "<defs><g id='x0'><rect width='1' height='1'/></g>";
        for (var i = 1; i < 20; i++) defs += $"<g id='x{i}'><use href='#x{i-1}'/><use href='#x{i-1}'/></g>";
        defs += "</defs><use href='#x19'/>";
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write(Svg(defs)), CancellationToken.None)).Failure);
    }

    [Theory]
    [InlineData("wmf-checksum", ImageDecodeFailure.Corrupt)]
    [InlineData("wmf-size", ImageDecodeFailure.Corrupt)]
    [InlineData("wmf-declared-short", ImageDecodeFailure.Corrupt)]
    [InlineData("wmf-early-eof", ImageDecodeFailure.Corrupt)]
    [InlineData("wmf-trailing", ImageDecodeFailure.Corrupt)]
    [InlineData("wmf-escape", ImageDecodeFailure.Blocked)]
    [InlineData("emf-size", ImageDecodeFailure.Corrupt)]
    [InlineData("emf-declared-short", ImageDecodeFailure.Corrupt)]
    [InlineData("emf-record-count", ImageDecodeFailure.Corrupt)]
    [InlineData("emf-early-eof", ImageDecodeFailure.Corrupt)]
    [InlineData("emf-trailing", ImageDecodeFailure.Corrupt)]
    [InlineData("emf-short-eof", ImageDecodeFailure.Corrupt)]
    [InlineData("emf-escape", ImageDecodeFailure.Blocked)]
    [InlineData("emf-named-escape", ImageDecodeFailure.Blocked)]
    [InlineData("emf-frame", ImageDecodeFailure.TooLarge)]
    public void MetafileRecordsAndFramesAreCheckedBeforeNativeRendering(string damage, ImageDecodeFailure expected)
    {
        var emf = damage.StartsWith("emf");
        var bytes = File.ReadAllBytes(TestImages.FixturePath(emf ? "vector-gdi.emf" : "vector-hand.wmf"));
        if (damage == "wmf-checksum") bytes[20] ^= 1;
        if (damage == "wmf-size") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), uint.MaxValue);
        if (damage == "wmf-declared-short") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), 9);
        if (damage == "wmf-early-eof") BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(44), 0);
        if (damage == "wmf-trailing") bytes = [.. bytes, 0, 0];
        if (damage == "wmf-escape") BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(44), 0x0626);
        if (damage == "emf-size") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), uint.MaxValue);
        if (damage == "emf-declared-short") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), 88);
        if (damage == "emf-record-count") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), 2);
        if (damage == "emf-early-eof") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4))), 14);
        if (damage == "emf-trailing") bytes = [.. bytes, 0, 0, 0, 0];
        if (damage == "emf-short-eof")
        {
            bytes = bytes[..^12];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), (uint)bytes.Length);
        }
        if (damage == "emf-escape") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4))), 105);
        if (damage == "emf-named-escape") BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4))), 110);
        if (damage == "emf-frame") BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(32), int.MaxValue);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(expected, Assert.Throws<ImageDecodeException>(() => MetafileSource.Validate(stream,
            emf ? ImageFileFormat.Emf : ImageFileFormat.Wmf, CancellationToken.None)).Failure);
    }

    [Fact]
    public void WmfLogicalTwipsAreConvertedToPhysicalPixels()
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath("vector-hand.wmf"));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), 1440);
        // SETWINDOWEXT: 9600 logical units are 640px at 96DPI, well below the 4096px limit.
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(10), 9600);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(66), 9600);
        ushort checksum = 0;
        for (var i = 0; i < 20; i += 2) checksum ^= BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), checksum);
        using var stream = new MemoryStream(bytes);
        MetafileSource.Validate(stream, ImageFileFormat.Wmf, CancellationToken.None);
    }

    [Fact]
    public void ExcessiveXmlDepthIsRejectedWithoutNativeRendering()
    {
        var content = string.Concat(Enumerable.Repeat("<g>", 140)) + string.Concat(Enumerable.Repeat("</g>", 140));
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write(Svg(content)), CancellationToken.None)).Failure);
    }

    [Fact]
    public void CombinedEmbeddedPixelBudgetIsCheckedBeforeNativeSvgRendering()
    {
        byte[] png;
        using (var source = TestImages.Solid(255, 0, 0, 4096, 4096)) png = source.ToByteArray(MagickFormat.Png);
        var uri = "data:image/png;base64," + Convert.ToBase64String(png);
        var content = Svg($"<image href='{uri}'/><image href='{uri}'/>");
        Assert.Equal(ImageDecodeFailure.TooLarge, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(Write(content), CancellationToken.None)).Failure);
    }

    [Fact]
    public void TruncatedSvgzIsReportedAsCorrupt()
    {
        var bytes = File.ReadAllBytes(TestImages.FixturePath("vector-shapes.svgz"));
        bytes[12] ^= 0xff;
        var path = Path.Combine(_folder, "cut.svgz");
        File.WriteAllBytes(path, bytes);
        Assert.Equal(ImageDecodeFailure.Corrupt, Assert.Throws<ImageDecodeException>(() => ImageDecoder.Decode(path, CancellationToken.None)).Failure);
    }
}
