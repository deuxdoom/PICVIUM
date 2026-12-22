using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Vector;

/// <summary>Validates a self-contained static SVG before the native renderer sees any XML.</summary>
internal static class SvgSource
{
    internal const int MaxBytes = 16 << 20;
    internal const int MaxRasterDimension = 4096;
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";
    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "svg", "g", "defs", "symbol", "use", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "text", "tspan", "textPath", "linearGradient", "radialGradient", "stop", "pattern", "mask", "clipPath",
        "filter", "feBlend", "feColorMatrix", "feComponentTransfer", "feComposite", "feConvolveMatrix",
        "feDiffuseLighting", "feDisplacementMap", "feDistantLight", "feDropShadow", "feFlood", "feFuncA", "feFuncR",
        "feFuncG", "feFuncB", "feGaussianBlur", "feImage", "feMerge", "feMergeNode", "feMorphology", "feOffset",
        "fePointLight", "feSpecularLighting", "feSpotLight", "feTile", "feTurbulence", "image", "a", "switch",
        "title", "desc", "marker", "view", "style",
    };
    private static readonly Regex Comments = new(@"/\*.*?\*/", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    private static readonly Regex Urls = new("url\\s*\\(\\s*(['\"]?)(.*?)\\1\\s*\\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Length = new(@"^([+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)\s*(px|in|cm|mm|pt|pc|%)?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex CssDimensions = new(@"(?:^|[;{])\s*(?:width|height|min-width|min-height|max-width|max-height)\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex RemainingUrl = new(@"\burl\s*(?:\(|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly HashSet<string> PaintAttributes = ["style", "fill", "stroke", "filter", "clip-path", "mask", "marker", "marker-start", "marker-mid", "marker-end", "cursor", "color-profile"];

    internal static (byte[] Bytes, ImagePixelSize Size) Read(Stream stream, bool compressed, ImageDecodeLimits limits, CancellationToken token)
    {
        if (stream.Length > MaxBytes) throw TooLarge();
        stream.Position = 0;
        using var unzip = compressed ? new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true) : null;
        var bytes = ReadBounded(unzip ?? stream, token);
        try
        {
            CheckDocumentTypes(bytes);
            using var input = new MemoryStream(bytes, writable: false);
            var settings = new XmlReaderSettings
            {
                // A plain document type is skipped, never read: no entity is declared and no address is opened.
                DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxBytes,
            };
            using (var guard = XmlReader.Create(input, settings))
            {
                var nodes = 0;
                while (guard.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (guard.Depth > 128 || ++nodes > 100_000) throw TooLarge();
                    if (guard.NodeType == XmlNodeType.ProcessingInstruction && guard.Name == "xml-stylesheet") throw Blocked();
                }
            }
            input.Position = 0;
            using var reader = XmlReader.Create(input, settings);
            var document = XDocument.Load(reader, LoadOptions.None);
            var root = document.Root;
            if (root is null || root.Name.LocalName != "svg" || root.Name.NamespaceName is not ("" or SvgNamespace))
                throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "The XML root is not SVG.");
            // Editor data such as Inkscape's sodipodi:namedview or an XMP packet is never drawn.
            document.DescendantNodes().OfType<XProcessingInstruction>().ToList().ForEach(p => p.Remove());
            root.Descendants().Where(e => e.Name.LocalName == "metadata" || e.Name.NamespaceName is not ("" or SvgNamespace))
                .ToList().ForEach(e => e.Remove());
            var count = 0;
            long embeddedPixels = 0;
            foreach (var element in root.DescendantsAndSelf())
            {
                token.ThrowIfCancellationRequested();
                if (++count > 100_000 || element.Ancestors().Take(129).Count() > 128) throw TooLarge();
                if (!Elements.Contains(element.Name.LocalName)) throw Blocked();
                // The bundled RSVG renderer silently omits textPath. Do not report a partial picture as a successful decode.
                if (element.Name.LocalName == "textPath")
                    throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "SVG text on a path is not supported by the renderer.");
                if (element.Name.NamespaceName == "") element.Name = XName.Get(element.Name.LocalName, SvgNamespace);
                // A link target is never followed or drawn, so only its content stays.
                element.Attributes().Where(a => !a.IsNamespaceDeclaration
                    && (a.Name.NamespaceName is not ("" or XlinkNamespace) && a.Name.Namespace != XNamespace.Xml
                        || a.Name.LocalName == "href" && element.Name.LocalName == "a")).ToList().ForEach(a => a.Remove());
                foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
                {
                    var name = attribute.Name.LocalName;
                    if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name is "base" or "src") throw Blocked();
                    if (name == "href") attribute.Value = Reference(attribute.Value, element.Name.LocalName, token, ref embeddedPixels);
                    else if (PaintAttributes.Contains(name)) attribute.Value = Css(attribute.Value, name == "style");
                }
                if (element.Name.LocalName == "style") element.Value = Css(element.Value, dimensions: true);
            }
            // The shipped renderer needs SVG 1.1 XLink for embedded images. SVG 2 href has the same target semantics.
            root.SetAttributeValue(XNamespace.Xmlns + "xlink", XlinkNamespace);
            foreach (var element in root.DescendantsAndSelf())
                if (element.Attribute("href") is { } href)
                {
                    element.SetAttributeValue(XName.Get("href", XlinkNamespace), href.Value);
                    href.Remove();
                }
            CheckExpansion(root);
            var size = RasterSize(root, limits);
            root.SetAttributeValue("width", size.Width.ToString(CultureInfo.InvariantCulture));
            root.SetAttributeValue("height", size.Height.ToString(CultureInfo.InvariantCulture));
            return (Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting)), size);
        }
        catch (XmlException ex)
        {
            throw new ImageDecodeException(bytes.AsSpan().IndexOf("<!DOCTYPE"u8) >= 0 ? ImageDecodeFailure.Blocked : ImageDecodeFailure.Corrupt,
                "The SVG XML could not be read safely.", ex);
        }
        catch (RegexMatchTimeoutException ex) { throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "SVG validation exceeded its limit.", ex); }
    }

    /// <summary>Allows only a plain document type (name and public or system identifier). An internal subset can
    /// declare entities and attribute defaults, so skipping it could silently change the picture.</summary>
    private static void CheckDocumentTypes(ReadOnlySpan<byte> bytes)
    {
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var marker = encoding.GetBytes("<!DOCTYPE");
            for (var rest = bytes; rest.IndexOf(marker) is >= 0 and var start;)
            {
                rest = rest[(start + marker.Length)..];
                var text = encoding.GetString(rest[..Math.Min(rest.Length, 4096)]);
                var quote = '\0';
                var end = 0;
                for (; end < text.Length; end++)
                {
                    var c = text[end];
                    if (quote != '\0') { if (c == quote) quote = '\0'; }
                    else if (c is '"' or '\'') quote = c;
                    else if (c == '[') throw Blocked();
                    else if (c == '>') break;
                }
                if (end == text.Length) throw Blocked();
            }
        }
    }

    private static byte[] ReadBounded(Stream stream, CancellationToken token)
    {
        using var result = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (result.Length + read > MaxBytes) throw TooLarge();
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    private static string Css(string value, bool dimensions)
    {
        value = Comments.Replace(value, "");
        if (value.Contains('\\') || value.Contains('@') || value.Contains('\0')) throw Blocked();
        if (dimensions && CssDimensions.IsMatch(value)) throw Blocked(); // root viewport size must remain app-controlled
        foreach (Match url in Urls.Matches(value))
            if (!url.Groups[2].Value.Trim().StartsWith('#')) throw Blocked();
        // An incomplete or unrecognised URL token is never passed through to the renderer.
        var remainder = Urls.Replace(value, "");
        if (RemainingUrl.IsMatch(remainder)) throw Blocked();
        return value;
    }

    private static string Reference(string value, string element, CancellationToken token, ref long embeddedPixels)
    {
        value = value.Trim();
        if (value.StartsWith('#')) return "#" + Fragment(value[1..]);
        if (element is not ("image" or "feImage")) throw Blocked();
        var prefix = value.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase) ? "data:image/png;base64,"
            : value.StartsWith("data:image/jpeg;base64,", StringComparison.OrdinalIgnoreCase) ? "data:image/jpeg;base64," : null;
        if (prefix is null) throw Blocked();
        byte[] bytes;
        try { bytes = Convert.FromBase64String(value[prefix.Length..]); }
        catch (FormatException ex) { throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "An embedded image is invalid.", ex); }
        if (bytes.Length > 4 << 20) throw TooLarge();
        var format = ImageFormats.Detect(bytes.AsSpan(0, Math.Min(bytes.Length, ImageFormats.HeaderLength)));
        if (format != (prefix.Contains("png") ? ImageFileFormat.Png : ImageFileFormat.Jpeg)) throw Blocked();
        using var image = new MagickImage();
        image.Ping(bytes, new MagickReadSettings { Format = ImageFormats.Get(format.Value).Coder });
        token.ThrowIfCancellationRequested();
        if (image.Width > MaxRasterDimension || image.Height > MaxRasterDimension) throw TooLarge();
        embeddedPixels += (long)image.Width * image.Height;
        if (embeddedPixels > (long)MaxRasterDimension * MaxRasterDimension) throw TooLarge();
        return prefix + Convert.ToBase64String(bytes);
    }

    private static string Fragment(string value)
    {
        var id = Uri.UnescapeDataString(value.Trim());
        try { return XmlConvert.VerifyName(id); }
        catch (XmlException) { throw Blocked(); }
    }

    // A compact XML tree can expand exponentially through use/paint references. Check before native rendering.
    private static void CheckExpansion(XElement root)
    {
        var ids = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in root.DescendantsAndSelf())
            if (element.Attribute("id") is { } id && !ids.TryAdd(id.Value, element)) throw Corrupt();
        var memo = new Dictionary<XElement, long>();
        var visiting = new HashSet<XElement>();
        long Count(XElement element)
        {
            if (memo.TryGetValue(element, out var cached)) return cached;
            if (!visiting.Add(element) || visiting.Count > 128) throw Blocked();
            long cost = 1;
            void Add(XElement target)
            {
                cost += Count(target);
                if (cost > 100_000) throw TooLarge();
            }
            foreach (var child in element.Elements()) Add(child);
            foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                if (attribute.Name.LocalName == "href" && attribute.Value.StartsWith('#')
                    && ids.TryGetValue(Fragment(attribute.Value[1..]), out var target)) Add(target);
                foreach (Match url in Urls.Matches(attribute.Value))
                    if (ids.TryGetValue(Fragment(url.Groups[2].Value.Trim()[1..]), out target)) Add(target);
            }
            if (element.Name.LocalName == "style")
                foreach (Match url in Urls.Matches(element.Value))
                    if (ids.TryGetValue(Fragment(url.Groups[2].Value.Trim()[1..]), out var target)) Add(target);
            visiting.Remove(element);
            memo[element] = cost;
            return cost;
        }
        _ = Count(root);
    }

    private static ImagePixelSize RasterSize(XElement root, ImageDecodeLimits limits)
    {
        double[]? viewBox = null;
        if (root.Attribute("viewBox") is { } box)
        {
            viewBox = box.Value.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN).ToArray();
            if (viewBox.Length != 4 || viewBox.Any(v => !double.IsFinite(v)) || viewBox[2] <= 0 || viewBox[3] <= 0) throw Corrupt();
        }
        var width = Pixels(root.Attribute("width")?.Value);
        var height = Pixels(root.Attribute("height")?.Value);
        if (viewBox is not null)
        {
            if (width is null && height is { } h) width = h * viewBox[2] / viewBox[3];
            if (height is null && width is { } w) height = w * viewBox[3] / viewBox[2];
        }
        width ??= viewBox?[2] ?? 300;
        height ??= viewBox?[3] ?? 150;
        if (!double.IsFinite(width.Value) || !double.IsFinite(height.Value) || width <= 0 || height <= 0) throw Corrupt();
        root.SetAttributeValue("viewBox", root.Attribute("viewBox")?.Value ?? FormattableString.Invariant($"0 0 {width} {height}"));
        var cap = Math.Min(MaxRasterDimension, limits.MaxDimension);
        var scale = Math.Min(1, Math.Min(cap / width.Value, cap / height.Value));
        scale = Math.Min(scale, Math.Sqrt(limits.MaxPixels / width.Value / height.Value));
        var size = new ImagePixelSize(Math.Max(1, (int)Math.Floor(width.Value * scale)), Math.Max(1, (int)Math.Floor(height.Value * scale)));
        if (size.PixelCount > limits.MaxPixels) throw TooLarge();
        return size;
    }

    private static double? Pixels(string? value)
    {
        if (value is null) return null;
        var match = Length.Match(value.Trim());
        if (!match.Success) throw Corrupt();
        var number = double.Parse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        return match.Groups[2].Value switch
        {
            "%" => null, "in" => number * 96, "cm" => number * 96 / 2.54, "mm" => number * 96 / 25.4,
            "pt" => number * 96 / 72, "pc" => number * 16, _ => number,
        };
    }

    private static ImageDecodeException Blocked() => new(ImageDecodeFailure.Blocked, "SVG scripts, external resources or unsupported active content are blocked.");
    private static ImageDecodeException TooLarge() => new(ImageDecodeFailure.TooLarge, "The SVG exceeds a document or raster limit.");
    private static ImageDecodeException Corrupt() => new(ImageDecodeFailure.Corrupt, "The SVG has invalid dimensions.");
}
