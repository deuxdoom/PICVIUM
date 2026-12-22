using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Picvium.Imaging;

public enum JpegOrientationOperation { RotateLeft, RotateRight, Rotate180, FlipHorizontal, FlipVertical }

/// <summary>Changes only EXIF orientation; JPEG scan data and existing metadata bytes are retained.</summary>
public static class JpegOrientationEditor
{
    public const int MaximumBytes = 256 << 20;
    // EXIF transforms, represented by the two columns of their orthogonal 2D matrix.
    private static readonly (int A, int B, int C, int D)[] Matrices =
        [(0,0,0,0), (1,0,0,1), (-1,0,0,1), (-1,0,0,-1), (1,0,0,-1), (0,1,1,0), (0,-1,1,0), (0,-1,-1,0), (0,1,-1,0)];
    public static int Compose(int orientation, JpegOrientationOperation operation)
    {
        if (orientation is < 1 or > 8) throw new InvalidDataException("Invalid EXIF orientation.");
        var n = operation switch { JpegOrientationOperation.RotateRight => 6, JpegOrientationOperation.RotateLeft => 8,
            JpegOrientationOperation.Rotate180 => 3, JpegOrientationOperation.FlipHorizontal => 2, JpegOrientationOperation.FlipVertical => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(operation)) };
        var p = Matrices[n]; var q = Matrices[orientation];
        var product = (p.A*q.A+p.B*q.C, p.A*q.B+p.B*q.D, p.C*q.A+p.D*q.C, p.C*q.B+p.D*q.D);
        return Array.IndexOf(Matrices, product);
    }

    public static byte[] Transform(byte[] source, JpegOrientationOperation operation)
    {
        if (source.Length > MaximumBytes) throw new IOException("JPEG exceeds the orientation edit size limit.");
        if (source.Length < 4 || source[0] != 255 || source[1] != 216) throw new InvalidDataException("Not a JPEG.");
        var position = 2; var exifStart = -1; var exifEnd = -1; var scan = -1;
        while (position < source.Length)
        {
            var start = position;
            if (source[position++] != 255) throw new InvalidDataException("Invalid JPEG marker.");
            while (position < source.Length && source[position] == 255) position++;
            if (position >= source.Length) throw new InvalidDataException("Truncated JPEG marker.");
            var marker = source[position++];
            if (marker == 218) { scan = start; break; }
            if (marker is 0 or 216 or 217 or >= 208 and <= 215) throw new InvalidDataException("Unexpected JPEG marker.");
            if (marker == 1) continue;
            if (position + 2 > source.Length) throw new InvalidDataException("Truncated JPEG segment.");
            var length = BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(position));
            if (length < 2 || position + length > source.Length) throw new InvalidDataException("Invalid JPEG segment length.");
            if (marker == 225 && source.AsSpan(position + 2, length - 2).StartsWith("Exif\0\0"u8))
            {
                if (exifStart >= 0) throw new InvalidDataException("Multiple EXIF segments are ambiguous.");
                exifStart = start; exifEnd = position + length;
            }
            position += length;
        }
        if (scan < 0 || position + 2 > source.Length) throw new InvalidDataException("JPEG has no scan.");
        var scanHeader = BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(position));
        if (scanHeader < 6 || position + scanHeader > source.Length || source.AsSpan(position + scanHeader).IndexOf(new byte[] { 255, 217 }) < 0)
            throw new InvalidDataException("Truncated JPEG scan.");
        byte[] payload;
        if (exifStart < 0)
        {
            payload = new byte[32]; "Exif\0\0II"u8.CopyTo(payload); payload[8] = 42; payload[10] = 8;
            payload[14] = 1; payload[16] = 0x12; payload[17] = 1; payload[18] = 3; payload[20] = 1;
            payload[24] = (byte)Compose(1, operation);
            exifStart = exifEnd = scan;
        }
        else
        {
            var content = exifStart;
            while (source[content] == 255) content++;
            content += 3; // marker and segment length
            payload = source.AsSpan(content, exifEnd - content).ToArray();
            var tiff = payload.AsSpan(6);
            if (tiff.Length < 8) throw new InvalidDataException("Truncated EXIF.");
            var little = tiff.StartsWith("II"u8);
            if (!little && !tiff.StartsWith("MM"u8)) throw new InvalidDataException("Invalid EXIF byte order.");
            ushort U16(ReadOnlySpan<byte> bytes) => little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
            uint U32(ReadOnlySpan<byte> bytes) => little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
            void W16(Span<byte> bytes, ushort value) { if (little) BinaryPrimitives.WriteUInt16LittleEndian(bytes, value); else BinaryPrimitives.WriteUInt16BigEndian(bytes, value); }
            void W32(Span<byte> bytes, uint value) { if (little) BinaryPrimitives.WriteUInt32LittleEndian(bytes, value); else BinaryPrimitives.WriteUInt32BigEndian(bytes, value); }
            if (U16(tiff[2..]) != 42) throw new InvalidDataException("Invalid EXIF TIFF header.");
            var offset = U32(tiff[4..]);
            if (offset < 8 || offset > tiff.Length - 2) throw new InvalidDataException("Invalid EXIF directory offset.");
            var count = U16(tiff[(int)offset..]);
            var end = (long)offset + 2 + count * 12 + 4;
            if (end > tiff.Length) throw new InvalidDataException("Truncated EXIF directory.");
            var orientationOffset = -1;
            for (var i = 0; i < count; i++)
            {
                var entry = (int)offset + 2 + i * 12;
                if (U16(tiff[entry..]) != 274) continue;
                if (orientationOffset >= 0 || U16(tiff[(entry+2)..]) != 3 || U32(tiff[(entry+4)..]) != 1)
                    throw new InvalidDataException("Invalid EXIF orientation entry.");
                orientationOffset = entry + 8;
            }
            if (orientationOffset >= 0) W16(tiff[orientationOffset..], (ushort)Compose(U16(tiff[orientationOffset..]), operation));
            else
            {
                if (count == ushort.MaxValue) throw new InvalidDataException("EXIF directory is full.");
                var entries = new List<byte[]>();
                for (var i = 0; i < count; i++) entries.Add(tiff.Slice((int)offset + 2 + i * 12, 12).ToArray());
                var entry = new byte[12]; W16(entry, 274); W16(entry.AsSpan(2), 3); W32(entry.AsSpan(4), 1); W16(entry.AsSpan(8), (ushort)Compose(1, operation));
                entries.Add(entry); entries.Sort((a,b) => U16(a).CompareTo(U16(b)));
                var oldLength = tiff.Length;
                var expanded = new byte[payload.Length + 2 + entries.Count * 12 + 4];
                payload.CopyTo(expanded, 0);
                W32(expanded.AsSpan(10), (uint)oldLength);
                W16(expanded.AsSpan(payload.Length), (ushort)entries.Count);
                for (var i = 0; i < entries.Count; i++) entries[i].CopyTo(expanded, payload.Length + 2 + i * 12);
                tiff.Slice((int)end - 4, 4).CopyTo(expanded.AsSpan(expanded.Length - 4));
                payload = expanded;
            }
        }
        if (payload.Length + 2 > ushort.MaxValue) throw new InvalidDataException("EXIF segment cannot fit the new directory.");
        var result = new byte[source.Length - (exifEnd - exifStart) + payload.Length + 4];
        source.AsSpan(0, exifStart).CopyTo(result);
        result[exifStart] = 255; result[exifStart + 1] = 225;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(exifStart + 2), (ushort)(payload.Length + 2));
        payload.CopyTo(result, exifStart + 4);
        source.AsSpan(exifEnd).CopyTo(result.AsSpan(exifStart + payload.Length + 4));
        return result;
    }

    public static void Apply(string path, string expectedHash, JpegOrientationOperation operation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (info.Length > MaximumBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("JPEG cannot be safely edited.");
        var bytes = File.ReadAllBytes(path);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != expectedHash) throw new IOException("Source changed after confirmation.");
        UltraHdrJpeg.CheckOriginalEdit(bytes, token);
        var transformed = Transform(bytes, operation);
        var temporary = Path.Combine(info.DirectoryName!, $".picvium-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(transformed); output.Flush(true); }
            token.ThrowIfCancellationRequested();
            using (var current = File.OpenRead(path))
                if (Convert.ToHexString(SHA256.HashData(current)) != expectedHash) throw new IOException("Source changed during orientation edit.");
            File.Move(temporary, path, true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("JPEG temporary cleanup failed."); }
        }
    }
}
