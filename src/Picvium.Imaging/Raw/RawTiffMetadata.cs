using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Raw;

/// <summary>A source RAW image directory, before LibRaw turns the sensor data into RGB16.</summary>
internal sealed record RawTiffPlane(ImagePixelSize Size, IReadOnlyList<uint> StoredSampleBits, int? Orientation, uint Compression = 0,
    uint Directory = 0);

/// <summary>Source TIFF/DNG metadata; a preview's RGB8 is never reported as RAW precision.</summary>
internal sealed record RawTiffInformation(bool IsDng, IReadOnlyList<RawTiffPlane> Planes, DateTime? CapturedAt)
{
    internal bool HasRawContent => IsDng || Planes.Count > 0;
}

// Preflight for C2b. The application does not enable RAW coders until the full decode/UI path is verified.
internal sealed class RawTiffMetadata
{
    internal const long MaxFileBytes = 512L << 20;
    private const int MaxDirectories = 10_000, MaxEntries = 100_000, MaxDepth = 32, MaxArrayValues = 65_536;
    private readonly Stream _stream;
    private readonly ImageDecodeLimits _limits;
    private readonly CancellationToken _token;
    private readonly bool _little;
    private readonly HashSet<uint> _done = [];
    private readonly HashSet<uint> _visiting = [];
    private readonly List<RawTiffPlane> _planes = [];
    private int _entries;
    private bool _isDng;
    private DateTime? _captured;

    private RawTiffMetadata(Stream stream, ImageDecodeLimits limits, CancellationToken token, bool little)
        => (_stream, _limits, _token, _little) = (stream, limits, token, little);

    internal static RawTiffInformation? Read(Stream stream, ImageDecodeLimits limits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var position = stream.Position;
        try
        {
            if (stream.Length < 8) return null;
            Span<byte> header = stackalloc byte[8];
            stream.Position = 0;
            stream.ReadExactly(header);
            var little = header[0] == 'I' && header[1] == 'I';
            var big = header[0] == 'M' && header[1] == 'M';
            if (!little && !big) return null;
            var reader = new RawTiffMetadata(stream, limits, token, little);
            // Classic TIFF only. ORF/RW2/BigTIFF use other identifiers and are separate C2b/C3 paths.
            if (reader.U16(header[2..]) != 42) return null;
            reader.Visit(reader.U32(header[4..]), 0);
            if ((reader._isDng || reader._planes.Count > 0) && stream.Length > MaxFileBytes)
                throw TooLarge("The RAW source exceeds the file-size limit.");
            return new RawTiffInformation(reader._isDng, reader._planes.ToArray(), reader._captured);
        }
        catch (EndOfStreamException error)
        {
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The TIFF metadata is truncated.", error);
        }
        finally { stream.Position = position; }
    }

    private void Visit(uint offset, int depth)
    {
        var peers = new List<uint>();
        try
        {
            while (offset != 0)
            {
                _token.ThrowIfCancellationRequested();
                if (offset < 8) throw Corrupt("A TIFF directory points into the file header.");
                if (_visiting.Contains(offset)) throw Corrupt("The TIFF directory references form a cycle.");
                if (_done.Contains(offset)) break;
                if (depth > MaxDepth || _done.Count + _visiting.Count >= MaxDirectories)
                    throw TooLarge("Too many TIFF directories.");
                _visiting.Add(offset);
                peers.Add(offset);
                offset = ReadDirectory(offset, depth);
            }
        }
        finally
        {
            foreach (var peer in peers) { _visiting.Remove(peer); _done.Add(peer); }
        }
    }

    private uint ReadDirectory(uint offset, int depth)
    {
        Span<byte> number = stackalloc byte[2];
        Read(offset, number);
        var count = U16(number);
        _entries += count;
        if (_entries > MaxEntries) throw TooLarge("Too many TIFF metadata entries.");
        var directory = new byte[12 * count + 4];
        Read(offset + 2L, directory);
        var tags = new Dictionary<ushort, Entry>();
        for (var index = 0; index < count; index++)
        {
            _token.ThrowIfCancellationRequested();
            var value = directory.AsSpan(index * 12, 12);
            // Keep the first occurrence; duplicated optional EXIF tags are not trusted more than the first.
            tags.TryAdd(U16(value), new Entry(U16(value[2..]), U32(value[4..]), value[8..12].ToArray()));
        }
        var isDng = tags.TryGetValue(50706, out var version) && version.Type == 1 && version.Count == 4
            && Bytes(version, 4)[0] == 1;
        _isDng |= isDng;
        var width = Scalar(tags, 256); var height = Scalar(tags, 257);
        var photometric = Scalar(tags, 262);
        var reduced = (Scalar(tags, 254) & 1) != 0;
        var raw = photometric is 32803 or 34892 || isDng && !reduced && photometric == 2;
        if (raw)
        {
            if (width == 0 || height == 0) throw Corrupt("The source RAW directory has no valid dimensions.");
            if (width > _limits.MaxDimension || height > _limits.MaxDimension || (ulong)width * height > (ulong)_limits.MaxPixels)
                throw TooLarge("The source RAW directory dimensions exceed the limit.");
            var orientation = Scalar(tags, 274);
            _planes.Add(new RawTiffPlane(new ImagePixelSize((int)width, (int)height), Values(tags, 258),
                orientation is >= 1 and <= 8 ? (int)orientation : null, Scalar(tags, 259), offset));
            CheckPayload(tags, 273, 279);
            CheckPayload(tags, 324, 325);
        }
        if (tags.TryGetValue(36867, out var date) && date.Type == 2 && date.Count <= 64)
        {
            var text = Encoding.ASCII.GetString(Bytes(date, 64)).TrimEnd('\0').Trim();
            if (DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var captured))
                _captured ??= DateTime.SpecifyKind(captured, DateTimeKind.Unspecified);
        }
        foreach (var child in Values(tags, 330)) Visit(child, depth + 1);
        Visit(Scalar(tags, 34665), depth + 1);
        // Next directories are peers, not extra nesting, but still count toward the directory/entry limits.
        return U32(directory.AsSpan(12 * count));
    }

    private void CheckPayload(Dictionary<ushort, Entry> tags, ushort offsetsTag, ushort countsTag)
    {
        if (!tags.ContainsKey(offsetsTag) && !tags.ContainsKey(countsTag)) return;
        var offsets = Values(tags, offsetsTag); var sizes = Values(tags, countsTag);
        if (offsets.Length == 0 || offsets.Length != sizes.Length) throw Corrupt("RAW strips/tiles have inconsistent ranges.");
        for (var index = 0; index < offsets.Length; index++) CheckRange(offsets[index], sizes[index]);
    }

    private uint Scalar(Dictionary<ushort, Entry> tags, ushort tag)
    {
        if (!tags.TryGetValue(tag, out var entry) || entry.Count != 1) return 0;
        var values = Values(entry);
        return values.Length == 1 ? values[0] : 0;
    }

    private uint[] Values(Dictionary<ushort, Entry> tags, ushort tag)
        => tags.TryGetValue(tag, out var entry) ? Values(entry) : [];

    private uint[] Values(Entry entry)
    {
        if (entry.Type is not (1 or 3 or 4 or 13)) return [];
        if (entry.Count > MaxArrayValues) throw TooLarge("The TIFF metadata array exceeds the limit.");
        var size = entry.Type is 4 or 13 ? 4 : entry.Type == 3 ? 2 : 1;
        var bytes = Bytes(entry, MaxArrayValues * 4);
        var result = new uint[entry.Count];
        for (var index = 0; index < result.Length; index++)
            result[index] = size == 1 ? bytes[index] : size == 2 ? U16(bytes.AsSpan(index * 2)) : U32(bytes.AsSpan(index * 4));
        return result;
    }

    private byte[] Bytes(Entry entry, int limit)
    {
        var size = entry.Type switch { 1 or 2 or 7 => 1, 3 => 2, 4 or 13 => 4, _ => 0 };
        var count = (ulong)entry.Count * (uint)size;
        if (size == 0) return [];
        if (count > (uint)limit) throw TooLarge("The TIFF metadata value exceeds the limit.");
        if (count <= 4) return entry.Value[..(int)count];
        var bytes = new byte[(int)count];
        Read(U32(entry.Value), bytes);
        return bytes;
    }

    private void Read(long offset, Span<byte> bytes)
    {
        CheckRange(offset, bytes.Length);
        _stream.Position = offset;
        _stream.ReadExactly(bytes);
    }
    private void CheckRange(long offset, long count)
    {
        if (offset < 0 || count < 0 || offset > _stream.Length || count > _stream.Length - offset)
            throw Corrupt("The TIFF metadata or RAW payload range is outside the file.");
    }
    private ushort U16(ReadOnlySpan<byte> value) => _little ? BinaryPrimitives.ReadUInt16LittleEndian(value) : BinaryPrimitives.ReadUInt16BigEndian(value);
    private uint U32(ReadOnlySpan<byte> value) => _little ? BinaryPrimitives.ReadUInt32LittleEndian(value) : BinaryPrimitives.ReadUInt32BigEndian(value);
    private static ImageDecodeException Corrupt(string text) => new(ImageDecodeFailure.Corrupt, text);
    private static ImageDecodeException TooLarge(string text) => new(ImageDecodeFailure.TooLarge, text);
    private sealed record Entry(ushort Type, uint Count, byte[] Value);
}
