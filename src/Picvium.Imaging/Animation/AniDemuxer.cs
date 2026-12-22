using System.Buffers.Binary;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Animation;

/// <summary>
/// Reads a Windows animated cursor: RIFF "ACON" with "anih" (frame and step counts, default rate in 1/60 s,
/// flags), LIST "fram" of "icon" chunks (each a complete ICO/CUR file), and optional "rate" and "seq " arrays
/// (one entry per step). The engine has no ANI coder; each step's icon is decoded with the ICO/CUR coder.
/// </summary>
internal static class AniDemuxer
{
    private const uint IconFlag = 1;     // AF_ICON: frames are ICO/CUR files, not raw bitmaps
    private const uint SequenceFlag = 2; // AF_SEQUENCE: a "seq " chunk orders the steps

    public static AnimationContainer? Read(byte[] data)
    {
        if (data.Length < 12 || !data.AsSpan().StartsWith("RIFF"u8) || !data.AsSpan(8, 4).SequenceEqual("ACON"u8))
            return null;
        var declared = 8 + (long)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        var end = (int)Math.Min(data.Length, declared);
        int frameCount = 0, stepCount = 0;
        uint defaultRate = 0, flags = 0;
        var icons = new List<byte[]>();
        uint[]? rates = null, sequence = null;
        var truncated = data.Length < declared;
        var position = 12;
        while (position + 8 <= end)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4));
            if (position + 8 + (long)size > end)
            {
                truncated = true;
                break;
            }
            var type = data.AsSpan(position, 4);
            var payload = data.AsSpan(position + 8, (int)size);
            if (type.SequenceEqual("anih"u8) && size >= 36)
            {
                frameCount = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]), int.MaxValue);
                stepCount = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]), int.MaxValue);
                defaultRate = BinaryPrimitives.ReadUInt32LittleEndian(payload[28..]);
                flags = BinaryPrimitives.ReadUInt32LittleEndian(payload[32..]);
                if ((ulong)frameCount > EngineSecurityPolicy.ListLength || (ulong)stepCount > EngineSecurityPolicy.ListLength)
                    throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The animated cursor has too many steps.");
            }
            else if (type.SequenceEqual("LIST"u8) && size >= 4 && payload[..4].SequenceEqual("fram"u8))
            {
                truncated |= !ReadIcons(payload[4..], icons);
            }
            else if (type.SequenceEqual("rate"u8))
            {
                rates = UInt32Array(payload);
            }
            else if (type.SequenceEqual("seq "u8))
            {
                sequence = UInt32Array(payload);
            }
            position += 8 + (int)size + (int)(size & 1);
        }
        if ((flags & IconFlag) == 0 || icons.Count == 0)
            return null; // raw-bitmap ANI frames are not supported (FORMAT_SUPPORT_SCOPE.md)

        if (!truncated && frameCount > icons.Count)
            throw Corrupt("The animated cursor is missing declared icon frames.");
        frameCount = frameCount > 0 ? Math.Min(frameCount, icons.Count) : icons.Count;
        if ((flags & SequenceFlag) != 0 && (sequence is null || stepCount > sequence.Length))
            throw Corrupt("The animated cursor is missing its step sequence.");
        if (sequence is not null && sequence.Any(index => index >= frameCount))
            throw Corrupt("The animated cursor sequence references an unavailable frame.");
        var steps = (flags & SequenceFlag) != 0 && sequence is not null
            ? sequence.Select(index => (int)index).ToArray()
            : Enumerable.Range(0, frameCount).ToArray();
        if (stepCount > 0 && stepCount < steps.Length)
            steps = steps[..stepCount];
        if ((ulong)steps.Length > EngineSecurityPolicy.ListLength)
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The animated cursor has too many steps.");

        var frames = new List<EncodedFrame>(steps.Length);
        var canvas = new ImagePixelSize(0, 0);
        for (var step = 0; step < steps.Length; step++)
        {
            var icon = icons[steps[step]];
            if (LargestEntry(icon) is not { } entry)
                return null;
            canvas = new ImagePixelSize(Math.Max(canvas.Width, entry.Width), Math.Max(canvas.Height, entry.Height));
            var jiffies = rates is not null && step < rates.Length ? rates[step] : defaultRate;
            // Each step replaces the whole picture; a smaller frame leaves the rest transparent.
            frames.Add(new EncodedFrame(new PixelRect(0, 0, entry.Width, entry.Height), TimeSpan.FromSeconds(jiffies / 60.0),
                FrameDisposal.Background, FrameBlend.Source, icon[2] == 2 ? MagickFormat.Cur : MagickFormat.Ico, icon,
                entry.Index));
        }
        return new AnimationContainer(canvas, 0, frames, truncated);
    }

    private static bool ReadIcons(ReadOnlySpan<byte> list, List<byte[]> icons)
    {
        var position = 0;
        while (position + 8 <= list.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(list[(position + 4)..]);
            if (position + 8 + (long)size > list.Length)
                return false;
            if (list.Slice(position, 4).SequenceEqual("icon"u8))
            {
                if ((ulong)icons.Count >= EngineSecurityPolicy.ListLength)
                    throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The animated cursor has too many icons.");
                icons.Add(list.Slice(position + 8, (int)size).ToArray());
            }
            position += 8 + (int)size + (int)(size & 1);
        }
        return true;
    }

    // ICO/CUR directory: 6-byte header, then 16-byte entries (width and height bytes, 0 = 256).
    private static (uint Index, int Width, int Height)? LargestEntry(byte[] icon)
    {
        if (icon.Length < 22 || icon[0] != 0 || icon[1] != 0 || icon[2] is not (1 or 2))
            return null;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(icon.AsSpan(4));
        if (count == 0 || 6 + 16 * count > icon.Length)
            return null;
        (uint Index, int Width, int Height)? best = null;
        for (var i = 0; i < count; i++)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(icon.AsSpan(6 + 16 * i + 8));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(icon.AsSpan(6 + 16 * i + 12));
            if (length == 0 || offset < 6 + 16 * count || (ulong)offset + length > (ulong)icon.Length)
                throw Corrupt("An animated cursor icon entry lies outside its frame.");
            var width = icon[6 + 16 * i] == 0 ? 256 : icon[6 + 16 * i];
            var height = icon[7 + 16 * i] == 0 ? 256 : icon[7 + 16 * i];
            if (best is null || width * height > best.Value.Width * best.Value.Height)
                best = ((uint)i, width, height);
        }
        return best;
    }

    private static uint[] UInt32Array(ReadOnlySpan<byte> payload)
    {
        if (payload.Length % 4 != 0)
            throw Corrupt("An animated cursor step table is not a complete DWORD array.");
        if ((ulong)(payload.Length / 4) > EngineSecurityPolicy.ListLength)
            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The animated cursor step table is too large.");
        var values = new uint[payload.Length / 4];
        for (var i = 0; i < values.Length; i++)
            values[i] = BinaryPrimitives.ReadUInt32LittleEndian(payload[(i * 4)..]);
        return values;
    }

    private static ImageDecodeException Corrupt(string message) => new(ImageDecodeFailure.Corrupt, message);
}
