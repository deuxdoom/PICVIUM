using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Imaging;
using Picvium.Imaging.Animation;

namespace Picvium.Imaging;

public static partial class ImageEncoder
{
    public static bool CanPreserveAnimation(SaveFormatInfo format) => format.Extension is "gif" or "webp" or "png";

    public static Task SaveAnimationAsync(string source, string target, SaveFormatInfo format, int quality, ImageSaveOptions options,
        CancellationToken token, string? expectedTargetHash = null) => Task.Run(() =>
    {
        if (!CanPreserveAnimation(format)) throw new ArgumentException("This format does not preserve animation.");
        using var animation = AnimationDecoder.Open(source, token);
        if (animation is null) { Save(source, null, [], target, format, quality, token, expectedTargetHash, options); return; }
        if (animation.IsTruncated) throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "A damaged animation cannot be preserved in full.");
        var profiles = new List<IImageProfile>();
        if (options.PreserveMetadata)
        {
            using var first = ImageDecoder.Decode(source, token); using var image = first.Detach();
            foreach (var name in image.ProfileNames.Where(n => n is "exif" or "xmp" or "iptc"))
                if (image.GetProfile(name) is { } profile) profiles.Add(profile);
        }
        target = Path.GetFullPath(target); var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".picvium-{Guid.NewGuid():N}.tmp");
        try
        {
            if (format.Extension == "png") WriteApng(animation, profiles, temporary, options, token);
            else if (format.Extension == "gif") WriteGifFrames(animation, profiles, temporary, options, token);
            else WriteWebpFrames(animation, profiles, temporary, quality, options, token);
            token.ThrowIfCancellationRequested();
            if (expectedTargetHash is not null)
            { using var current = File.OpenRead(target); if (Convert.ToHexString(SHA256.HashData(current)) != expectedTargetHash) throw new EditorSourceChangedException(); }
            File.Move(temporary, target, true);
        }
        catch (MagickException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (MagickException ex) { throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "Animation encoding failed.", ex); }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("Animation export temporary cleanup failed."); }
        }
    }, token);

    private static MagickImage AnimationFrame(IAnimationSource animation, int index, CancellationToken token)
    {
        var bytes = animation.ReadFrame(index, token);
        token.ThrowIfCancellationRequested();
        var image = new MagickImage(bytes, new PixelReadSettings((uint)animation.Size.Width, (uint)animation.Size.Height, StorageType.Char, PixelMapping.BGRA));
        image.SetProfile(ColorProfiles.SRGB); return image;
    }

    private static void WriteApng(IAnimationSource animation, IReadOnlyList<IImageProfile> profiles, string path, ImageSaveOptions options, CancellationToken token)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(new byte[] {137,80,78,71,13,10,26,10}); uint sequence = 0; var delays = animation.Delays;
        for (var index = 0; index < animation.FrameCount; index++)
        {
            token.ThrowIfCancellationRequested();
            using var image = AnimationFrame(animation, index, token);
            foreach (var profile in profiles) image.SetProfile(profile);
            Prepare(image, ForExtension("png")!, 0, options);
            image.Depth = 8; image.ColorType = ColorType.TrueColorAlpha;
            image.Settings.SetDefines(new ImageMagick.Formats.PngWriteDefines { ColorType = ColorType.TrueColorAlpha, BitDepth = 8 });
            var png = image.ToByteArray(MagickFormat.Png);
            var position = 8;
            var chunks = new List<(string Type, byte[] Data)>();
            while (position + 12 <= png.Length)
            {
                var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position)));
                if (length < 0 || length > png.Length - position - 12) throw new InvalidDataException("Invalid encoded PNG.");
                var type = System.Text.Encoding.ASCII.GetString(png, position + 4, 4);
                chunks.Add((type, png.AsSpan(position + 8, length).ToArray())); position += length + 12;
            }
            if (index == 0)
            {
                WritePngChunk(output, "IHDR"u8, chunks.Single(c => c.Type == "IHDR").Data);
                var control = new byte[8]; BinaryPrimitives.WriteUInt32BigEndian(control, (uint)animation.FrameCount);
                BinaryPrimitives.WriteUInt32BigEndian(control.AsSpan(4), (uint)Math.Max(0, animation.PlayCount)); WritePngChunk(output, "acTL"u8, control);
                foreach (var chunk in chunks.Where(c => c.Type is not ("IHDR" or "IDAT" or "IEND"))) WritePngChunk(output, System.Text.Encoding.ASCII.GetBytes(chunk.Type), chunk.Data);
            }
            var frame = new byte[26]; BinaryPrimitives.WriteUInt32BigEndian(frame, sequence++);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)animation.Size.Width); BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(8), (uint)animation.Size.Height);
            var milliseconds = Math.Max(1, Math.Round(delays[index].TotalMilliseconds));
            var denominator = milliseconds <= ushort.MaxValue ? 1000 : 1;
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(20), (ushort)Math.Clamp(denominator == 1000 ? milliseconds : Math.Round(milliseconds / 1000), 1, ushort.MaxValue));
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(22), (ushort)denominator);
            frame[24] = 0; frame[25] = 0; // full-canvas SOURCE frames
            WritePngChunk(output, "fcTL"u8, frame);
            foreach (var chunk in chunks.Where(c => c.Type == "IDAT"))
                if (index == 0) WritePngChunk(output, "IDAT"u8, chunk.Data);
                else
                {
                    var data = new byte[chunk.Data.Length + 4]; BinaryPrimitives.WriteUInt32BigEndian(data, sequence++); chunk.Data.CopyTo(data, 4); WritePngChunk(output, "fdAT"u8, data);
                }
        }
        WritePngChunk(output, "IEND"u8, []); output.Flush(true);
    }
    private static void WritePngChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(bytes, checked((uint)data.Length)); output.Write(bytes); output.Write(type); output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(bytes, Crc32.Compute(type, data)); output.Write(bytes);
    }
}
