using System.Buffers.Binary;
using System.Security.Cryptography;
using Avalonia.Media.Imaging;
using Picvium.Core.Theming;

namespace Picvium.App;

/// <summary>Content-addressed icon pixels avoid starting the full image engine on subsequent empty launches.</summary>
internal static class IconBitmapCache
{
    private const int MaxEntryBytes = 1 << 20;
    private const int MaximumEntries = 256;

    internal static string EntryPath(string directory, IconThemeFile file, int pixels)
        => Path.Combine(directory, $"v1-{pixels}-{(file.IsSvg ? 's' : 'p')}-{Convert.ToHexStringLower(SHA256.HashData(file.Data))}.png");

    internal static Bitmap? Read(string path, int pixels)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length is < 24 or > MaxEntryBytes) return null;
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            // Check PNG dimensions before a native decoder can allocate for a damaged/untrusted cache entry.
            if (!bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                || !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
            var width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
            var height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20));
            if (width == 0 || height == 0 || width > pixels || height > pixels) return null;
            using var memory = new MemoryStream(bytes, writable: false);
            return new Bitmap(memory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static void Write(string path, Bitmap bitmap, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bitmap.Save(temporary, new PngBitmapEncoderOptions());
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* caching is optional */ }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void Trim(string directory)
    {
        try
        {
            // Bounded to a few themes/scales; content changes never reuse stale pixels.
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("v1-*.png")
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaximumEntries))
            {
                try { file.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
