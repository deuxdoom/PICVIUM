using System.Buffers.Binary;

namespace Picvium.Imaging.Vector;

/// <summary>Bounds the native GDI+ input and record walk before asking the engine to render it.</summary>
internal static class MetafileSource
{
    internal static void Validate(Stream stream, ImageFileFormat format, CancellationToken token)
    {
        if (stream.Length > SvgSource.MaxBytes) throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The metafile exceeds its file limit.");
        var bytes = new byte[stream.Length];
        stream.Position = 0;
        stream.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        if (format == ImageFileFormat.Emf) Emf(bytes, token); else Wmf(bytes, token);
        stream.Position = 0;
    }

    private static void Emf(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        if (bytes.Length < 88 || U32(bytes, 0) != 1 || U32(bytes, 4) < 88
            || U32(bytes, 40) != 0x464d4520 || U32(bytes, 48) != bytes.Length) throw Corrupt();
        var declaredRecords = U32(bytes, 52);
        if (declaredRecords < 2) throw Corrupt();
        if (declaredRecords > 100_000) throw TooLarge();
        // rclFrame uses 0.01 mm, independent of the creator's monitor DPI.
        var width = (long)I32(bytes, 32) - I32(bytes, 24);
        var height = (long)I32(bytes, 36) - I32(bytes, 28);
        CheckSize(width * 96.0 / 2540, height * 96.0 / 2540);
        var position = 0;
        var records = 0;
        while (position + 8 <= bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            if (++records > 100_000) throw TooLarge();
            var type = U32(bytes, position);
            var size = U32(bytes, position + 4);
            if (size < 8 || size % 4 != 0 || (ulong)position + size > (ulong)bytes.Length) throw Corrupt();
            if (position != 0 && type == 1) throw Corrupt(); // Only the first record can be EMR_HEADER.
            if (type is 105 or 106 or 110 or 102 or 103) throw Blocked(); // DRAWESCAPE, EXTESCAPE, NAMEDESCAPE, OpenGL records
            position += (int)size;
            if (type == 14)
            {
                if (size < 20 || position != bytes.Length || records != declaredRecords) throw Corrupt();
                return; // EMR_EOF must terminate the declared metafile, not hide subsequent records.
            }
        }
        throw Corrupt();
    }

    private static void Wmf(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        var position = 0;
        var unitsPerInch = 0;
        if (bytes.Length >= 22 && U32(bytes, 0) == 0x9ac6cdd7)
        {
            ushort checksum = 0;
            for (var i = 0; i < 20; i += 2) checksum ^= U16(bytes, i);
            if (checksum != U16(bytes, 20)) throw Corrupt();
            var inch = U16(bytes, 14);
            if (inch == 0) throw Corrupt();
            unitsPerInch = inch;
            CheckSize(((int)I16(bytes, 10) - I16(bytes, 6)) * 96.0 / inch,
                ((int)I16(bytes, 12) - I16(bytes, 8)) * 96.0 / inch);
            position = 22;
        }
        if (bytes.Length < position + 18 || U16(bytes, position) is not (1 or 2) || U16(bytes, position + 2) != 9
            || U16(bytes, position + 4) is not (0x100 or 0x300)
            || U32(bytes, position + 6) * 2UL != (ulong)(bytes.Length - position)) throw Corrupt();
        position += 18;
        var records = 0;
        while (position + 6 <= bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            if (++records > 100_000) throw TooLarge();
            var words = U32(bytes, position);
            var type = U16(bytes, position + 4);
            if (words < 3 || (ulong)position + words * 2UL > (ulong)bytes.Length) throw Corrupt();
            if ((type & 0xff) == 0x26) throw Blocked(); // META_ESCAPE, including PostScript/printer escapes
            if (type == 0x020c && words >= 5 && unitsPerInch > 0)
                CheckSize(Math.Abs((double)I16(bytes, position + 8)) * 96 / unitsPerInch,
                    Math.Abs((double)I16(bytes, position + 6)) * 96 / unitsPerInch);
            position += (int)(words * 2);
            if (type == 0)
            {
                if (words != 3 || position != bytes.Length) throw Corrupt();
                return;
            }
        }
        throw Corrupt();
    }

    private static void CheckSize(double width, double height)
    {
        if (width <= 0 || height <= 0) throw Corrupt();
        if (width > SvgSource.MaxRasterDimension || height > SvgSource.MaxRasterDimension) throw TooLarge();
    }
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    private static int I32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    private static short I16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt16LittleEndian(bytes[offset..]);
    private static ImageDecodeException Corrupt() => new(ImageDecodeFailure.Corrupt, "The metafile header or record is invalid.");
    private static ImageDecodeException TooLarge() => new(ImageDecodeFailure.TooLarge, "The metafile exceeds a rendering limit.");
    private static ImageDecodeException Blocked() => new(ImageDecodeFailure.Blocked, "Metafile escape records are blocked.");
}
