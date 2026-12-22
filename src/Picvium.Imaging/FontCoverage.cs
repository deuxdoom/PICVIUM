using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace Picvium.Imaging;

/// <summary>
/// Tells which characters a font file can draw, from its character map alone (formats 4 and 12 of the first face).
/// The outlines are never read, so checking a large system font collection stays cheap.
/// </summary>
internal static class FontCoverage
{
    private const int MaximumMapBytes = 4 << 20;
    private static readonly ConcurrentDictionary<(string Path, long Length, long Modified), byte[]> Maps = new();

    /// <summary>Characters of <paramref name="text"/> without a glyph; all of them when the file cannot be read.</summary>
    internal static int Missing(string path, string text)
    {
        byte[] map;
        try
        {
            var file = new FileInfo(path);
            map = Maps.GetOrAdd((file.FullName, file.Length, file.LastWriteTimeUtc.Ticks), key => ReadMap(key.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { map = []; }
        return text.EnumerateRunes().Count(rune => !Covers(map, rune.Value));
    }

    private static byte[] ReadMap(string path)
    {
        using var file = File.OpenRead(path);
        uint start = 0;
        if (Read(file, 0, 16) is var head && BinaryPrimitives.ReadUInt32BigEndian(head) == 0x74746366) // "ttcf"
            start = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(12));
        var tables = BinaryPrimitives.ReadUInt16BigEndian(Read(file, start + 4, 2));
        var directory = Read(file, start + 12, tables * 16);
        for (var i = 0; i < tables; i++)
        {
            var entry = directory.AsSpan(i * 16, 16);
            if (BinaryPrimitives.ReadUInt32BigEndian(entry) != 0x636D6170) continue; // "cmap"
            var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            if (length is < 4 or > MaximumMapBytes) return [];
            return Unicode(Read(file, offset, (int)length));
        }
        return [];
    }

    private static byte[] Read(FileStream file, long offset, int length)
    {
        var bytes = new byte[length];
        file.Position = offset;
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The widest Unicode subtable: format 12 covers every plane, format 4 the first one.</summary>
    private static byte[] Unicode(byte[] cmap)
    {
        byte[] best = [];
        for (var i = 0; i < U16(cmap, 2); i++)
        {
            var (platform, encoding) = (U16(cmap, 4 + i * 8), U16(cmap, 6 + i * 8));
            if (platform != 0 && !(platform == 3 && encoding is 1 or 10)) continue;
            var offset = U32(cmap, 8 + i * 8);
            if (offset >= cmap.Length) continue;
            var table = cmap[(int)offset..];
            var format = U16(table, 0);
            if (format == 12 || format == 4 && best.Length == 0) best = table;
            if (format == 12) break;
        }
        return best;
    }

    private static bool Covers(byte[] map, int character)
    {
        if (map.Length == 0) return false;
        if (U16(map, 0) == 12)
        {
            var (low, high) = (0L, (long)U32(map, 12) - 1);
            while (low <= high)
            {
                var middle = (low + high) / 2;
                var group = 16 + middle * 12;
                if (character < U32(map, group)) high = middle - 1;
                else if (character > U32(map, group + 4)) low = middle + 1;
                else return U32(map, group + 8) + (character - U32(map, group)) != 0;
            }
            return false;
        }
        if (character > 0xFFFE) return false;
        var bytes = U16(map, 6); // twice the number of segments
        for (var segment = 0; segment < bytes; segment += 2)
        {
            if (character > U16(map, 14 + segment)) continue;
            var first = U16(map, 16 + bytes + segment);
            if (character < first) return false;
            var delta = U16(map, 16 + 2 * bytes + segment);
            var rangeAt = 16 + 3 * bytes + segment;
            var range = U16(map, rangeAt);
            return (range == 0 ? (character + delta) & 0xFFFF : U16(map, rangeAt + range + 2 * (character - first))) != 0;
        }
        return false;
    }

    // Values beyond a damaged table read as zero: no glyph.
    private static int U16(byte[] data, long offset)
        => offset >= 0 && offset + 2 <= data.Length ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)offset)) : 0;

    private static uint U32(byte[] data, long offset)
        => offset >= 0 && offset + 4 <= data.Length ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)offset)) : 0;
}
