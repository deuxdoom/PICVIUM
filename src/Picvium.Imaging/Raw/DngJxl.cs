using System.Buffers.Binary;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Raw;

/// <summary>
/// DNG 1.7 raw data compressed with JPEG XL (Compression 52546, T1-FMT-C3d, D-065). LibRaw needs the Adobe DNG SDK 1.7
/// for it; instead, the engine's JPEG XL decoder (the one .jxl files use) decodes every strip or tile of an in-memory
/// copy. The samples are appended uncompressed and only the raw directory's Compression, byte offsets/counts and, for
/// 9..15-bit data, BitsPerSample are patched, so every other tag, preview and opcode list stays byte-identical for
/// LibRaw. The source file is only read.
/// </summary>
internal static class DngJxl
{
    internal const uint Compression = 52546;
    private const long MaxDecodedBytes = 1L << 30;

    internal static bool Needed(RawTiffInformation? directories) => directories?.Planes.Any(p => p.Compression == Compression) == true;

    internal static MemoryStream Transcode(Stream source, RawTiffInformation directories, ImageDecodeLimits limits, CancellationToken token)
    {
        if (source.Length > RawTiffMetadata.MaxFileBytes) throw TooLarge();
        var bytes = new byte[source.Length];
        source.Position = 0;
        for (var position = 0; position < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            position += source.ReadAtLeast(bytes.AsSpan(position, Math.Min(1 << 20, bytes.Length - position)), 1);
        }
        var little = bytes[0] == 'I';
        var output = new MemoryStream();
        try
        {
            output.Write(bytes);
            long decoded = 0;
            foreach (var plane in directories.Planes.Where(p => p.Compression == Compression))
                decoded = Plane(bytes, little, plane.Directory, output, decoded, limits, token);
            output.Position = 0;
            return output;
        }
        catch (MagickException ex) { output.Dispose(); throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "A JPEG XL raw segment is damaged.", ex); }
        catch { output.Dispose(); throw; }
    }

    private static long Plane(byte[] file, bool little, uint directory, MemoryStream output, long decoded, ImageDecodeLimits limits, CancellationToken token)
    {
        var tags = Directory(file, little, directory);
        var width = Scalar(file, little, tags, 256); var height = Scalar(file, little, tags, 257);
        var samples = (int)(tags.ContainsKey(277) ? Scalar(file, little, tags, 277) : 1);
        var bits = Array(file, little, tags, 258);
        if (width == 0 || height == 0 || bits.Length != samples || bits.Distinct().Count() != 1) throw Corrupt();
        var depth = (int)bits[0];
        if (samples is not (1 or 3) || depth is < 8 or > 16 || tags.ContainsKey(339) && Scalar(file, little, tags, 339) != 1
            || samples > 1 && tags.ContainsKey(284) && Scalar(file, little, tags, 284) != 1)
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "This JPEG XL DNG sample layout is not supported.");
        ImageDecoder.CheckLimits(new ImagePixelSize((int)Math.Min(width, int.MaxValue), (int)Math.Min(height, int.MaxValue)), limits);
        var tiled = tags.ContainsKey(324);
        var (offsetsTag, countsTag) = tiled ? ((ushort)324, (ushort)325) : ((ushort)273, (ushort)279);
        uint segmentWidth, segmentHeight;
        if (tiled) { segmentWidth = Scalar(file, little, tags, 322); segmentHeight = Scalar(file, little, tags, 323); }
        else { segmentWidth = width; segmentHeight = tags.ContainsKey(278) ? Math.Min(Scalar(file, little, tags, 278), height) : height; }
        if (segmentWidth == 0 || segmentHeight == 0) throw Corrupt();
        if (segmentWidth > int.MaxValue || segmentHeight > int.MaxValue) throw TooLarge();
        ImageDecoder.CheckLimits(new ImagePixelSize((int)segmentWidth, (int)segmentHeight), limits);
        var across = (width + segmentWidth - 1) / segmentWidth;
        var down = (height + segmentHeight - 1) / segmentHeight;
        var offsets = Array(file, little, tags, offsetsTag); var counts = Array(file, little, tags, countsTag);
        if (offsets.Length != counts.Length || offsets.Length != (long)across * down) throw Corrupt();
        if (tags[offsetsTag].Type != 4 || tags[countsTag].Type is not (3 or 4))
            throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "This JPEG XL DNG offset layout is not supported.");
        var size = depth > 8 ? 2 : 1;
        var newOffsets = new uint[offsets.Length]; var newCounts = new uint[offsets.Length];
        for (var index = 0; index < offsets.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var x = (uint)(index % across) * segmentWidth; var y = (uint)(index / across) * segmentHeight;
            // Strips are as tall as the rows left; tiles keep their full (padded) size.
            var rows = tiled ? segmentHeight : Math.Min(segmentHeight, height - y);
            var stored = (long)segmentWidth * rows * samples * size;
            decoded += stored;
            if (decoded > MaxDecodedBytes || output.Length + stored > System.Array.MaxLength) throw TooLarge();
            if ((long)offsets[index] + counts[index] > file.Length || counts[index] == 0) throw Corrupt();
            var data = new ReadOnlySpan<byte>(file, (int)offsets[index], (int)counts[index]);
            var settings = new MagickReadSettings { Format = MagickFormat.Jxl };
            using var image = new MagickImage();
            image.Ping(data, settings);
            // A segment decodes at its stored size, or cropped to the image for edge tiles.
            var visibleWidth = Math.Min(segmentWidth, width - x); var visibleHeight = Math.Min(rows, height - y);
            if (!(image.Width == segmentWidth && image.Height == rows || image.Width == visibleWidth && image.Height == visibleHeight)) throw Corrupt();
            image.Read(data, settings);
            token.ThrowIfCancellationRequested();
            // libjxl returns samples normalized to 16 bits whatever its own depth; they are mapped back to BitsPerSample.
            if (image.HasAlpha || image.ChannelCount != samples) throw Corrupt();
            using var pixels = image.GetPixelsUnsafe();
            var values = pixels.ToShortArray(0, 0, image.Width, image.Height, samples == 1 ? "R" : "RGB")
                ?? throw Corrupt();
            var segment = new byte[stored];
            var maximum = (1 << depth) - 1;
            var row = (int)image.Width * samples;
            for (var line = 0; line < image.Height; line++)
            for (var column = 0; column < row; column++)
            {
                // Quantum 16 back to the stored range; 16-bit samples are exact, smaller depths are rescaled.
                var value = values[line * row + column];
                var target = (line * (long)segmentWidth * samples + column) * size;
                if (size == 1) segment[target] = (byte)((value * 255 + 32767) / 65535);
                else BinaryPrimitives.WriteUInt16LittleEndian(segment.AsSpan((int)target), depth == 16 ? value : (ushort)((value * maximum + 32767) / 65535));
            }
            if (!little && size == 2)
                for (var i = 0; i < segment.Length; i += 2) (segment[i], segment[i + 1]) = (segment[i + 1], segment[i]);
            if (tags[countsTag].Type == 3 && stored > ushort.MaxValue)
                throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "This JPEG XL DNG offset layout is not supported.");
            newOffsets[index] = checked((uint)output.Length); newCounts[index] = (uint)stored;
            output.Write(segment);
        }
        var buffer = output.GetBuffer();
        Write(buffer, little, tags[259], 0, 1);
        for (var index = 0; index < newOffsets.Length; index++)
        {
            Write(buffer, little, tags[offsetsTag], index, newOffsets[index]);
            Write(buffer, little, tags[countsTag], index, newCounts[index]);
        }
        if (size == 2 && depth != 16) for (var index = 0; index < samples; index++) Write(buffer, little, tags[258], index, 16);
        return decoded;
    }

    private readonly record struct Entry(ushort Type, uint Count, int Value);

    private static Dictionary<ushort, Entry> Directory(byte[] file, bool little, uint offset)
    {
        if ((long)offset + 2 > file.Length) throw Corrupt();
        var count = U16(file, little, (int)offset);
        if ((long)offset + 2 + count * 12L + 4 > file.Length) throw Corrupt();
        var tags = new Dictionary<ushort, Entry>();
        for (var index = 0; index < count; index++)
        {
            var entry = (int)offset + 2 + index * 12;
            var type = U16(file, little, entry + 2); var values = U32(file, little, entry + 4);
            var unit = type switch { 1 or 2 or 7 => 1, 3 => 2, 4 or 13 => 4, _ => 0 };
            var length = (long)values * unit;
            var position = length <= 4 ? entry + 8 : (long)U32(file, little, entry + 8);
            if (unit != 0 && (long)position + length > file.Length) throw Corrupt();
            tags.TryAdd(U16(file, little, entry), new Entry(type, values, (int)position));
        }
        return tags;
    }

    private static uint[] Array(byte[] file, bool little, Dictionary<ushort, Entry> tags, ushort tag)
    {
        if (!tags.TryGetValue(tag, out var entry) || entry.Type is not (3 or 4) || entry.Count > 1 << 20) return [];
        var values = new uint[entry.Count];
        for (var index = 0; index < values.Length; index++)
            values[index] = entry.Type == 3 ? U16(file, little, entry.Value + index * 2) : U32(file, little, entry.Value + index * 4);
        return values;
    }

    private static uint Scalar(byte[] file, bool little, Dictionary<ushort, Entry> tags, ushort tag)
        => Array(file, little, tags, tag) is [var value] ? value : 0;

    private static void Write(byte[] buffer, bool little, Entry entry, int index, uint value)
    {
        var span = buffer.AsSpan(entry.Value + index * (entry.Type == 3 ? 2 : 4));
        if (entry.Type == 3)
        {
            if (little) BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)value); else BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)value);
        }
        else if (little) BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        else BinaryPrimitives.WriteUInt32BigEndian(span, value);
    }

    private static ushort U16(byte[] file, bool little, int offset)
        => little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(offset)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(offset));
    private static uint U32(byte[] file, bool little, int offset)
        => little ? BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset)) : BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(offset));
    private static ImageDecodeException Corrupt() => new(ImageDecodeFailure.Corrupt, "The JPEG XL raw data is invalid.");
    private static ImageDecodeException TooLarge() => new(ImageDecodeFailure.TooLarge, "The JPEG XL raw data exceeds a decoding limit.");
}
