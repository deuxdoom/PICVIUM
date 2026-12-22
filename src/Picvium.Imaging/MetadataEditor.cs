using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Picvium.Imaging.Animation;

namespace Picvium.Imaging;

/// <summary>Changes only JPEG APP1 or PNG iTXt XMP. Image scan/chunks and other metadata remain byte-identical.</summary>
public static class MetadataEditor
{
    public static bool Supports(ImageFileFormat format) => format is ImageFileFormat.Jpeg or ImageFileFormat.Png;
    public static void Apply(string path, string expectedHash, int rating, IReadOnlyList<string> keywords, CancellationToken token)
    {
        if (rating is < -1 or > 5 || keywords.Count > 100 || keywords.Any(k => k.Length > 512 || k.Any(char.IsControl))) throw new ArgumentException("Invalid rating or keywords.");
        token.ThrowIfCancellationRequested(); var file = new FileInfo(path);
        if (file.Length > 256L << 20 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("The file cannot be safely edited.");
        var source = File.ReadAllBytes(path); token.ThrowIfCancellationRequested();
        if (!Convert.ToHexString(SHA256.HashData(source)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase)) throw new IOException("The source changed before metadata editing.");
        var format = ImageFormats.Detect(source.AsSpan(0, Math.Min(source.Length, ImageFormats.HeaderLength)), Path.GetExtension(path), source.Length);
        if (format is null || !Supports(format.Value)) throw new NotSupportedException("Metadata writing supports JPEG and PNG.");
        if (format == ImageFileFormat.Jpeg) UltraHdrJpeg.CheckOriginalEdit(source, token);
        byte[]? old = null;
        if (format == ImageFileFormat.Jpeg) WalkJpeg(source, (_, _, payload) => { if (payload.Span.StartsWith(JpegXmp)) { if(old is not null) throw new InvalidDataException("Multiple XMP segments are ambiguous."); old = payload[JpegXmp.Length..].ToArray(); } });
        else WalkPng(source, (type, payload) => { if (type == "iTXt" && XmpText(payload.Span) is { } text) { if(old is not null) throw new InvalidDataException("Multiple XMP chunks are ambiguous."); old = text; } });
        var xmp = BuildXmp(old, rating, keywords); var output = format == ImageFileFormat.Jpeg ? Jpeg(source, xmp) : Png(source, xmp);
        var temporary = Path.Combine(file.DirectoryName!, $".picvium-meta-{Guid.NewGuid():N}{file.Extension}");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(output); stream.Flush(true); }
            token.ThrowIfCancellationRequested();
            using (var current = File.OpenRead(path))
                if (!Convert.ToHexString(SHA256.HashData(current)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase)) throw new IOException("The source changed during metadata editing.");
            token.ThrowIfCancellationRequested(); File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal static byte[] BuildXmp(byte[]? old, int rating, IReadOnlyList<string> keywords)
    {
        var rdf = ImageMetadata.Rdf; var dc = ImageMetadata.DublinCore; var xmp = ImageMetadata.XmpBasic;
        var xml = old is null ? new XDocument(new XElement(XName.Get("xmpmeta", "adobe:ns:meta/"), new XElement(rdf + "RDF", new XElement(rdf + "Description", new XAttribute(rdf + "about", ""))))) : ImageMetadata.ReadXmp(old);
        var description = xml.Descendants(rdf + "Description").FirstOrDefault() ?? throw new InvalidDataException("XMP has no RDF description.");
        xml.Descendants(xmp + "Rating").Remove(); xml.Descendants().Attributes(xmp + "Rating").Remove();
        xml.Descendants(dc + "subject").Remove(); xml.Descendants().Attributes(dc + "subject").Remove();
        description.Add(new XElement(xmp + "Rating", rating));
        description.Add(new XElement(dc + "subject", new XElement(rdf + "Bag", keywords.Select(k => new XElement(rdf + "li", k)))));
        return Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));
    }
    private static ReadOnlySpan<byte> JpegXmp => "http://ns.adobe.com/xap/1.0/\0"u8;
    private static ReadOnlySpan<byte> PngXmp => "XML:com.adobe.xmp\0"u8;
    private static void WalkJpeg(byte[] bytes, Action<int, int, ReadOnlyMemory<byte>> visit)
    {
        var position = 2;
        while (position < bytes.Length)
        {
            var start = position; if (bytes[position++] != 255) throw new InvalidDataException("Invalid JPEG marker.");
            while (position < bytes.Length && bytes[position] == 255) position++;
            if (position >= bytes.Length) throw new InvalidDataException("Truncated JPEG marker.");
            var marker = bytes[position++]; if (marker == 218) return;
            if (marker == 1) continue;
            if (marker is 0 or 216 or 217 or >= 208 and <= 215 || position + 2 > bytes.Length) throw new InvalidDataException("Invalid JPEG segment.");
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position));
            if (length < 2 || position + length > bytes.Length) throw new InvalidDataException("Truncated JPEG segment.");
            var payload = bytes.AsMemory(position + 2, length - 2);
            if (marker == 225)
            {
                if (payload.Span.StartsWith("http://ns.adobe.com/xmp/extension/"u8)) throw new NotSupportedException("Extended XMP editing is unavailable.");
                visit(start, position + length, payload);
            }
            position += length;
        }
        throw new InvalidDataException("JPEG has no scan.");
    }
    private static byte[] Jpeg(byte[] source, byte[] xmp)
    {
        if (xmp.Length + JpegXmp.Length > 65533) throw new InvalidDataException("XMP exceeds a JPEG APP1 segment.");
        var remove = new List<(int Start, int End)>(); WalkJpeg(source, (a,b,p) => { if (p.Span.StartsWith(JpegXmp)) remove.Add((a,b)); });
        using var output = new MemoryStream(); output.Write(source.AsSpan(0, 2)); output.Write(new byte[] {255,225});
        Span<byte> length = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(xmp.Length + JpegXmp.Length + 2)); output.Write(length); output.Write(JpegXmp); output.Write(xmp);
        var offset = 2; foreach (var (start,end) in remove) { output.Write(source.AsSpan(offset, start-offset)); offset = end; } output.Write(source.AsSpan(offset)); return output.ToArray();
    }
    private static void WalkPng(byte[] bytes, Action<string, ReadOnlyMemory<byte>> visit)
    {
        var position = 8;
        while (position <= bytes.Length - 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position));
            if (length > int.MaxValue || position + (long)length + 12 > bytes.Length) throw new InvalidDataException("Truncated PNG chunk.");
            var type = Encoding.ASCII.GetString(bytes, position+4, 4); var payload = bytes.AsMemory(position+8, (int)length);
            if (Crc32.Compute(bytes.AsSpan(position+4,4), payload.Span) != BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position+8+(int)length))) throw new InvalidDataException("Invalid PNG CRC.");
            visit(type, payload); position += (int)length + 12; if (type == "IEND") return;
        }
        throw new InvalidDataException("PNG has no end chunk.");
    }
    private static byte[]? XmpText(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith(PngXmp)) return null;
        var offset = PngXmp.Length;
        if (bytes.Length < offset+4 || bytes[offset] != 0 || bytes[offset+1] != 0) throw new NotSupportedException("Compressed XMP editing is unavailable.");
        offset += 2; var language = bytes[offset..].IndexOf((byte)0); if (language < 0) throw new InvalidDataException("Invalid XMP text."); offset += language+1;
        var translated = bytes[offset..].IndexOf((byte)0); if (translated < 0) throw new InvalidDataException("Invalid XMP text."); return bytes[(offset+translated+1)..].ToArray();
    }
    private static byte[] Png(byte[] source, byte[] xmp)
    {
        using var output = new MemoryStream(); output.Write(source.AsSpan(0,8)); var offset = 8;
        WalkPng(source, (type,payload) =>
        {
            var size = payload.Length+12;
            if (type == "IEND")
            {
                var data = new byte[PngXmp.Length+4+xmp.Length]; PngXmp.CopyTo(data); xmp.CopyTo(data, PngXmp.Length+4);
                Span<byte> number = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length); output.Write(number); output.Write("iTXt"u8); output.Write(data);
                BinaryPrimitives.WriteUInt32BigEndian(number, Crc32.Compute("iTXt"u8, data)); output.Write(number);
            }
            if (!(type == "iTXt" && payload.Span.StartsWith(PngXmp))) output.Write(source.AsSpan(offset,size)); offset += size;
        });
        return output.ToArray();
    }
}
