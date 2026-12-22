using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ImageMagick;

namespace Picvium.Imaging;

public sealed record MetadataTag(string Group, string Name, string Value);
public sealed record DescriptiveMetadata(string? Title, IReadOnlyList<string> Keywords, int? Rating, IReadOnlyList<MetadataTag> Tags);
public sealed partial record ImageMetadata
{
    public DescriptiveMetadata? Descriptive { get; init; }
    internal static readonly XNamespace DublinCore = "http://purl.org/dc/elements/1.1/";
    internal static readonly XNamespace XmpBasic = "http://ns.adobe.com/xap/1.0/";
    internal static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    internal static XDocument ReadXmp(byte[] bytes)
    {
        if (bytes.Length > 1048576) throw new InvalidDataException("XMP exceeds its size limit.");
        using var input = new MemoryStream(bytes, false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1048576 });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
    private static DescriptiveMetadata ReadDescriptive(MagickImage image)
    {
        var tags = new List<MetadataTag>(); string? title = null; int? rating = null; var keywords = new List<string>();
        void Add(string group, string name, string? value)
        { if (tags.Count < 1024 && Clean(value) is { } clean) tags.Add(new(group, name, clean)); }
        if (Optional(() => image.GetExifProfile()) is { } exif)
            foreach (var tag in exif.Values.Take(768))
            {
                var value = Optional(tag.GetValue);
                var text = value is Array array ? string.Join(", ", array.Cast<object>().Take(32).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))) : Convert.ToString(value, CultureInfo.InvariantCulture);
                Add("EXIF", tag.Tag.ToString(), text);
            }
        if (Optional(() => image.GetIptcProfile()) is { } iptc)
            foreach (var tag in iptc.Values.Take(256))
            {
                var value = Clean(tag.Value); Add("IPTC", tag.Tag.ToString(), value);
                if (tag.Tag == IptcTag.Title) title ??= value;
                if (tag.Tag == IptcTag.Keyword && value is not null && keywords.Count < 100) keywords.Add(value);
            }
        if (Optional(() => image.GetXmpProfile()?.ToByteArray()) is { } raw)
            try
            {
                var xml = ReadXmp(raw);
                title = Clean(xml.Descendants(DublinCore + "title").FirstOrDefault()?.Value) ?? title;
                var subject = xml.Descendants(DublinCore + "subject").FirstOrDefault();
                if (subject is not null) keywords = subject.Descendants(Rdf + "li").Take(100).Select(e => Clean(e.Value)).OfType<string>().Distinct().ToList();
                var star = xml.Descendants(XmpBasic + "Rating").FirstOrDefault()?.Value
                    ?? xml.Descendants().Attributes(XmpBasic + "Rating").FirstOrDefault()?.Value;
                if (int.TryParse(star, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number is >= -1 and <= 5) rating = number;
                foreach (var element in xml.Descendants().Where(e => !e.HasElements).Take(512))
                    Add("XMP", element.Name.ToString(), element.Value);
                foreach (var attribute in xml.Descendants().Attributes().Where(a => !a.IsNamespaceDeclaration).Take(256))
                    Add("XMP", attribute.Name.ToString(), attribute.Value);
            }
            catch (Exception e) when (e is XmlException or InvalidDataException or ArgumentException) { }
        foreach(var name in image.AttributeNames.Where(n=>n.StartsWith("tiff:",StringComparison.Ordinal) || n.StartsWith("exif:",StringComparison.Ordinal)).Take(256))
            Add("Native",name,Optional(()=>image.GetAttribute(name)));
        return new(title, keywords.Distinct(StringComparer.Ordinal).ToArray(), rating, tags);
    }
}
