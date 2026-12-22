using System.Buffers.Binary;

namespace Picvium.Imaging;

internal static class ExifThumbnailBytes
{
    internal static (byte[] Jpeg, int Orientation)? Read(byte[] profile)
    {
        var start = profile.AsSpan().StartsWith("Exif\0\0"u8) ? 6 : 0;
        var bytes = profile.AsSpan(start);
        if (bytes.Length is < 8 or > 1048576) return null;
        var little = bytes.StartsWith("II"u8); if (!little && !bytes.StartsWith("MM"u8)) return null;
        ushort U16(ReadOnlySpan<byte> value) => little ? BinaryPrimitives.ReadUInt16LittleEndian(value) : BinaryPrimitives.ReadUInt16BigEndian(value);
        uint U32(ReadOnlySpan<byte> value) => little ? BinaryPrimitives.ReadUInt32LittleEndian(value) : BinaryPrimitives.ReadUInt32BigEndian(value);
        if (U16(bytes[2..]) != 42) return null;
        var first = U32(bytes[4..]); if (first < 8 || first > bytes.Length - 2) return null;
        var firstCount = U16(bytes[(int)first..]); var next = (long)first + 2 + firstCount * 12;
        if (next > bytes.Length - 4) return null;
        var offset = U32(bytes[(int)next..]); if (offset < 8 || offset == first || offset > bytes.Length - 2) return null;
        var count = U16(bytes[(int)offset..]); if (count > 4096 || (long)offset + 2 + count * 12 + 4 > bytes.Length) return null;
        uint jpeg = 0, length = 0; var orientation = 0;
        for (var i = 0; i < count; i++)
        {
            var entry = (int)offset + 2 + i * 12; var tag = U16(bytes[entry..]); var type = U16(bytes[(entry + 2)..]);
            if (U32(bytes[(entry + 4)..]) != 1) continue;
            if (tag == 513 && type == 4) jpeg = U32(bytes[(entry + 8)..]);
            if (tag == 514 && type == 4) length = U32(bytes[(entry + 8)..]);
            if (tag == 274 && type == 3) orientation = U16(bytes[(entry + 8)..]);
        }
        if (jpeg < 8 || length is < 4 or > 1048576 || jpeg + (long)length > bytes.Length) return null;
        var encoded = bytes.Slice((int)jpeg, (int)length);
        return encoded.StartsWith(new byte[] {255,216}) ? (encoded.ToArray(), orientation is >= 1 and <= 8 ? orientation : 0) : null;
    }
}
