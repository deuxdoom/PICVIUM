using System.Buffers.Binary;
using ImageMagick;

namespace Picvium.Imaging.Tests;

/// <summary>
/// 64×48 DNG 1.7 test files (T1-FMT-C3d): LinearRaw RGB or RGGB CFA with deterministic samples, stored uncompressed or
/// as lossless JPEG XL segments (engine encoder). Tiled files use 32×32 tiles; JPEG XL edge tiles are cropped to the image.
/// </summary>
internal static class SyntheticDng
{
    private const int Width = 64, Height = 48, Tile = 32, RowsPerStrip = 20;

    internal static byte[] Write(int samples, int bits, bool tiled, int orientation, bool jpegXl)
    {
        var maximum = (1 << bits) - 1;
        ushort Sample(int x, int y, int c) => (ushort)(256 + (x * 523 + y * 1031 + c * 4099 + (x >= 32 ? 9000 : 0) + (y >= 24 ? 17000 : 0)) % (maximum - 512));
        var segments = new List<byte[]>();
        var (segmentWidth, segmentHeight) = tiled ? (Tile, Tile) : (Width, RowsPerStrip);
        for (var top = 0; top < Height; top += segmentHeight)
        for (var left = 0; left < Width; left += segmentWidth)
        {
            var rows = tiled ? segmentHeight : Math.Min(segmentHeight, Height - top);
            if (!jpegXl)
            {
                var data = new byte[segmentWidth * rows * samples * 2];
                for (var y = 0; y < rows; y++)
                for (var x = 0; x < segmentWidth; x++)
                for (var c = 0; c < samples; c++)
                    if (top + y < Height && left + x < Width)
                        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(((y * segmentWidth + x) * samples + c) * 2), Sample(left + x, top + y, c));
                segments.Add(data);
                continue;
            }
            var width = Math.Min(segmentWidth, Width - left); var height = Math.Min(rows, Height - top);
            var quantum = new ushort[width * height * samples];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            for (var c = 0; c < samples; c++)
                quantum[(y * width + x) * samples + c] = (ushort)Math.Round(Sample(left + x, top + y, c) * 65535.0 / maximum);
            using var image = new MagickImage();
            // Raw samples, not colors: no colorspace conversion before the lossless encode.
            image.ReadPixels(quantum, new PixelReadSettings((uint)width, (uint)height, StorageType.Quantum, samples == 1 ? "I" : "RGB"));
            image.Depth = (uint)bits;
            image.Quality = 100; // lossless
            segments.Add(image.ToByteArray(MagickFormat.Jxl));
        }

        var tags = new SortedDictionary<ushort, (ushort Type, byte[] Data)>();
        void Add(ushort tag, ushort type, params uint[] values) => tags[tag] = (type, Values(type, values));
        Add(254, 4, 0); Add(256, 4, Width); Add(257, 4, Height);
        Add(258, 3, Enumerable.Repeat((uint)(jpegXl ? bits : 16), samples).ToArray());
        Add(259, 3, jpegXl ? 52546u : 1u); Add(262, 3, samples == 1 ? 32803u : 34892u); Add(274, 3, (uint)orientation);
        Add(277, 3, (uint)samples); Add(284, 3, 1);
        if (samples == 1) { Add(33421, 3, 2, 2); tags[33422] = (1, [0, 1, 1, 2]); }
        tags[271] = (2, "Picvium\0"u8.ToArray()); tags[272] = (2, "Synthetic JXL\0"u8.ToArray());
        tags[50706] = (1, [1, 7, 0, 0]); tags[50707] = (1, [1, 1, 0, 0]); tags[50708] = (2, "Picvium Synthetic JXL\0"u8.ToArray());
        Add(50717, 4, (uint)maximum);
        var identity = new byte[72];
        for (var i = 0; i < 9; i++) { BinaryPrimitives.WriteInt32LittleEndian(identity.AsSpan(i * 8), i % 4 == 0 ? 1 : 0); BinaryPrimitives.WriteInt32LittleEndian(identity.AsSpan(i * 8 + 4), 1); }
        tags[50721] = (10, identity);
        tags[50728] = (5, [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]);
        Add(50778, 3, 21);
        var (offsetsTag, countsTag) = tiled ? ((ushort)324, (ushort)325) : ((ushort)273, (ushort)279);
        if (tiled) { Add(322, 4, Tile); Add(323, 4, Tile); } else Add(278, 4, RowsPerStrip);
        Add(offsetsTag, 4, new uint[segments.Count]);
        Add(countsTag, 4, segments.Select(s => (uint)s.Length).ToArray());

        // Header, directory, out-of-line values, then the segments; offsets are patched once everything is placed.
        var directorySize = 2 + tags.Count * 12 + 4;
        var extra = new List<byte>();
        var entries = new List<byte>();
        var offsetsPosition = 0;
        foreach (var (tag, (type, data)) in tags)
        {
            var entry = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(entry, tag); BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(2), type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), (uint)(data.Length / Unit(type)));
            if (data.Length <= 4)
            {
                data.CopyTo(entry, 8);
                if (tag == offsetsTag) offsetsPosition = 8 + 2 + entries.Count + 8;
            }
            else
            {
                if (tag == offsetsTag) offsetsPosition = 8 + directorySize + extra.Count;
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), (uint)(8 + directorySize + extra.Count));
                extra.AddRange(data);
                if (extra.Count % 2 == 1) extra.Add(0);
            }
            entries.AddRange(entry);
        }
        var file = new List<byte>("II*\0"u8.ToArray());
        file.AddRange(BitConverter.GetBytes(8u));
        file.AddRange(BitConverter.GetBytes((ushort)tags.Count));
        file.AddRange(entries);
        file.AddRange(new byte[4]);
        file.AddRange(extra);
        var bytes = new List<uint>();
        foreach (var segment in segments) { bytes.Add((uint)file.Count); file.AddRange(segment); }
        var result = file.ToArray();
        for (var i = 0; i < bytes.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offsetsPosition + i * 4), bytes[i]);
        return result;
    }

    /// <summary>Overwrites an inline LONG value of the only directory (for mismatch tests).</summary>
    internal static void SetLong(byte[] dng, ushort tag, uint value)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(dng.AsSpan(8));
        for (var i = 0; i < count; i++)
            if (BinaryPrimitives.ReadUInt16LittleEndian(dng.AsSpan(10 + i * 12)) == tag)
                BinaryPrimitives.WriteUInt32LittleEndian(dng.AsSpan(10 + i * 12 + 8), value);
    }

    /// <summary>File offset of the first raw segment (for damage tests).</summary>
    internal static int FirstSegment(byte[] dng)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(dng.AsSpan(8));
        for (var i = 0; i < count; i++)
        {
            var entry = dng.AsSpan(10 + i * 12, 12);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            if (tag is not (273 or 324)) continue;
            var values = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            var pointer = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            return values == 1 ? pointer : (int)BinaryPrimitives.ReadUInt32LittleEndian(dng.AsSpan(pointer));
        }
        throw new InvalidOperationException("No raw segments.");
    }

    private static int Unit(ushort type) => type switch { 3 => 2, 4 => 4, 5 or 10 => 8, _ => 1 };

    private static byte[] Values(ushort type, uint[] values)
    {
        var data = new byte[values.Length * Unit(type)];
        for (var i = 0; i < values.Length; i++)
            if (type == 3) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)values[i]);
            else BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), values[i]);
        return data;
    }
}
