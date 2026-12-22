using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ImageMagick;

namespace Picvium.Imaging;

/// <summary>
/// Android Ultra HDR 1.1, SDR presentation. A display boost of one gives zero gain-map weight
/// for an SDR base. Validate the declared companion image without allocating a second pixel canvas.
/// </summary>
internal static class UltraHdrJpeg
{
    private static readonly XNamespace Gain = "http://ns.adobe.com/hdr-gain-map/1.0/";
    private static readonly XNamespace Container = "http://ns.google.com/photos/1.0/container/";
    private static readonly XNamespace Item = "http://ns.google.com/photos/1.0/container/item/";
    private static ReadOnlySpan<byte> XmpMarker => "http://ns.adobe.com/xap/1.0/\0"u8;
    private static ReadOnlySpan<byte> IsoMarker => "urn:iso:std:iso:ts:21496:-1\0"u8;

    internal static bool HasSignal(Stream input, ReadOnlySpan<byte> header, CancellationToken token)
        => ReadPacket(input, header, 0, input.Length, token, out var iso) is not null || iso;

    internal static void CheckOriginalEdit(byte[] jpeg, CancellationToken token)
    {
        using var input = new MemoryStream(jpeg, false);
        if (HasSignal(input, jpeg, token))
            throw new IOException("The original JPEG has gain-map metadata. Save an SDR copy first.");
    }

    internal static SourceHdrHandling SelectSdrBase(MagickImage image, Stream input, ReadOnlySpan<byte> header, CancellationToken token)
    {
        var packet = ReadPacket(input, header, 0, input.Length, token, out var iso);
        if (packet is null && !iso) return SourceHdrHandling.None;
        // An SDR export has neither a companion JPEG nor valid offsets into the original container.
        image.RemoveProfile("mpf");
        image.RemoveProfile("app2");
        if (packet is null) return SourceHdrHandling.Unverified;
        image.RemoveProfile("xmp");
        if (ReadXmp(packet) is not { } xml) return SourceHdrHandling.Unverified;
        var valid = ValidateDirectory(input, xml, token);
        // Retain unrelated XMP such as ratings and authors even if the companion is corrupt.
        xml.Descendants().Where(e => e.Name.Namespace == Gain || e.Name.Namespace == Container).Remove();
        xml.Descendants().Attributes().Where(a => a.Name.Namespace == Gain || a.Name.Namespace == Item
            || a.IsNamespaceDeclaration && (a.Value == Gain.NamespaceName || a.Value == Container.NamespaceName
                || a.Value == Item.NamespaceName)).Remove();
        image.SetProfile(new XmpProfile(Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting))));
        return valid ? SourceHdrHandling.UltraHdrSdrBase : SourceHdrHandling.Unverified;
    }

    private static XDocument? ReadXmp(byte[] packet)
    {
        try { return ImageMetadata.ReadXmp(packet); }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or ArgumentException) { return null; }
    }

    private static bool ValidateDirectory(Stream input, XDocument xml, CancellationToken token)
    {
        if (Property(xml, "Version") != "1.0" || !SdrBase(xml)) return false;
        var entries = xml.Descendants(Container + "Directory").Elements(ImageMetadata.Rdf + "Seq")
            .Elements(ImageMetadata.Rdf + "li").Elements(Container + "Item").Take(65).ToArray();
        if (entries.Length is < 2 or > 64 || (string?)entries[0].Attribute(Item + "Semantic") != "Primary"
            || (string?)entries[0].Attribute(Item + "Mime") != "image/jpeg") return false;
        var position = input.Length;
        long offset = 0, length = 0;
        for (var i = entries.Length - 1; i > 0; i--)
        {
            var entry = entries[i];
            if (!uint.TryParse((string?)entry.Attribute(Item + "Length"), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
                || !uint.TryParse((string?)entry.Attribute(Item + "Padding") ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out var padding))
                return false;
            position -= (long)bytes + padding;
            if (position < 4) return false;
            if ((string?)entry.Attribute(Item + "Semantic") != "GainMap") continue;
            if (offset != 0 || (string?)entry.Attribute(Item + "Mime") != "image/jpeg" || bytes < 8) return false;
            offset = position;
            length = bytes;
        }
        if (offset == 0) return false;
        Span<byte> eoi = stackalloc byte[2];
        ReadAt(input, [], offset + length - 2, eoi);
        if (eoi[0] != 0xff || eoi[1] != 0xd9) return false;
        var packet = ReadPacket(input, [], offset, length, token, out _);
        if (packet is null || ReadXmp(packet) is not { } gain) return false;
        if (Property(gain, "Version") != "1.0" || !SdrBase(gain)
            || !Number(Property(gain, "HDRCapacityMin") ?? "0", out var min) || min < 0
            || !Number(Property(gain, "HDRCapacityMax"), out var max) || max <= min) return false;
        var lower = Channels(gain, "GainMapMin", 0);
        var upper = Channels(gain, "GainMapMax", null);
        return lower is not null && upper is not null && lower.Zip(upper).All(pair => pair.First <= pair.Second)
            && Channels(gain, "Gamma", 1)?.All(value => value > 0) == true
            && Channels(gain, "OffsetSDR", 1.0 / 64)?.All(value => value >= 0) == true
            && Channels(gain, "OffsetHDR", 1.0 / 64)?.All(value => value >= 0) == true;
    }

    private static string? Property(XDocument xml, string name)
        => xml.Descendants().Attributes(Gain + name).FirstOrDefault()?.Value
            ?? xml.Descendants(Gain + name).FirstOrDefault()?.Value;
    private static bool SdrBase(XDocument xml)
        => string.Equals(Property(xml, "BaseRenditionIsHDR") ?? "False", "False", StringComparison.OrdinalIgnoreCase);
    private static bool Number(string? value, out double number)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static double[]? Channels(XDocument xml, string name, double? fallback)
    {
        var values = xml.Descendants(Gain + name).Elements(ImageMetadata.Rdf + "Seq").Elements(ImageMetadata.Rdf + "li")
            .Select(e => e.Value).Take(4).ToArray();
        if (values.Length == 0)
        {
            if (Property(xml, name) is not { } value) return fallback is { } f ? [f, f, f] : null;
            values = [value];
        }
        if (values.Length is not (1 or 3)) return null;
        var result = new double[3];
        for (var i = 0; i < result.Length; i++)
            if (!Number(values[values.Length == 1 ? 0 : i], out result[i])) return null;
        return result;
    }

    // Inspect only JPEG markers before the scan. Never search pixels for embedded file signatures.
    // Most SDR JPEGs fit the existing 1 KiB header, so no extra read is needed.
    private static byte[]? ReadPacket(Stream input, ReadOnlySpan<byte> header, long start, long length,
        CancellationToken token, out bool iso)
    {
        iso = false;
        if (length < 4 || start < 0 || start > input.Length - length) return null;
        Span<byte> marker = stackalloc byte[4];
        Span<byte> prefix = stackalloc byte[32];
        ReadAt(input, header, start, marker[..2]);
        if (marker[0] != 0xff || marker[1] != 0xd8) return null;
        var position = start + 2;
        var end = start + Math.Min(length, 1 << 20);
        byte[]? companionPacket = null;
        var hasFrame = false;
        for (var count = 0; count < 256 && position <= end - 4; count++)
        {
            token.ThrowIfCancellationRequested();
            ReadAt(input, header, position, marker);
            if (marker[0] != 0xff || marker[1] == 0xd9) break;
            if (marker[1] == 0xff) { position++; continue; }
            var bytes = BinaryPrimitives.ReadUInt16BigEndian(marker[2..]) - 2;
            position += 4;
            if (bytes < 0 || position > end - bytes) break;
            if (marker[1] == 0xda)
                return hasFrame && bytes >= 6 && position + bytes < start + length - 2 ? companionPacket : null;
            if (start != 0 && marker[1] is 0xc0 or 0xc1 or 0xc2)
            {
                if (bytes < 9 || hasFrame) return null;
                ReadAt(input, header, position, prefix[..6]);
                if (prefix[0] != 8 || prefix[5] is not (1 or 3) || bytes != 6 + 3 * prefix[5]
                    || BinaryPrimitives.ReadUInt16BigEndian(prefix[1..]) == 0
                    || BinaryPrimitives.ReadUInt16BigEndian(prefix[3..]) == 0) return null;
                hasFrame = true;
            }
            if (marker[1] is 0xe1 or 0xe2)
            {
                var tag = prefix[..Math.Min(prefix.Length, bytes)];
                ReadAt(input, header, position, tag);
                if (marker[1] == 0xe2 && tag.StartsWith(IsoMarker)) iso = true;
                if (marker[1] == 0xe1 && tag.StartsWith(XmpMarker))
                {
                    var data = new byte[bytes - XmpMarker.Length];
                    ReadAt(input, header, position + XmpMarker.Length, data);
                    if (data.AsSpan().IndexOf("http://ns.adobe.com/hdr-gain-map/1.0/"u8) >= 0
                        || data.AsSpan().IndexOf("http://ns.google.com/photos/1.0/container/"u8) >= 0
                            && data.AsSpan().IndexOf("GainMap"u8) >= 0)
                    {
                        if (start == 0) return data;
                        if (companionPacket is not null) return null;
                        companionPacket = data;
                    }
                }
            }
            position += bytes;
        }
        return null;
    }

    private static void ReadAt(Stream input, ReadOnlySpan<byte> header, long offset, Span<byte> target)
    {
        if (offset <= header.Length - target.Length) header.Slice((int)offset, target.Length).CopyTo(target);
        else { input.Position = offset; input.ReadExactly(target); }
    }
}
