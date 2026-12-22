using System.Security.Cryptography;
using System.Text;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

public sealed record ThumbnailPixels(ImagePixelSize Size, byte[] Bgra);
public sealed class ThumbnailDiskCache(string directory)
{
    private const long Budget = 256L << 20;
    private static readonly byte[] Magic = "PVTHMB02"u8.ToArray();
    private readonly string _directory = Path.GetFullPath(directory);
    private long _lastPrune;
    public string? Key(string source, int side, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var file = new FileInfo(source);
        if (file.Length > 512L << 20) return null;
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var cancellable = new CancellationReadStream(input, token);
        var digest = Convert.ToHexString(SHA256.HashData(cancellable));
        var path = OperatingSystem.IsLinux() ? file.FullName : file.FullName.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"srgb-exif-v3|{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{side}|{digest}")));
    }
    public ThumbnailPixels? Read(string key, CancellationToken token)
    {
        try
        {
            if (!SafeDirectory()) return null;
            var path = CachePath(key); if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is < 52 or > 16777268) return null;
            using var reader = new BinaryReader(input);
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual(Magic)) return null;
            var width = reader.ReadInt32(); var height = reader.ReadInt32(); var length = reader.ReadInt32();
            if (width is < 1 or > 2048 || height is < 1 or > 2048 || length != (long)width * height * 4 || input.Length != length + 52L) return null;
            var hash = reader.ReadBytes(32); var pixels = reader.ReadBytes(length); token.ThrowIfCancellationRequested();
            return pixels.Length == length && SHA256.HashData(pixels).AsSpan().SequenceEqual(hash) ? new(new(width, height), pixels) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
    public void Store(string key, ThumbnailPixels pixels, CancellationToken token)
    {
        if (pixels.Size.Width is < 1 or > 2048 || pixels.Size.Height is < 1 or > 2048 || pixels.Bgra.LongLength != pixels.Size.PixelCount * 4) return;
        string? temporary = null;
        try
        {
            if (!SafeDirectory()) return;
            Directory.CreateDirectory(_directory);
            var path = CachePath(key);
            if (File.Exists(path) && !Owned(path)) return;
            temporary = Path.Combine(_directory, $"thumb-{Guid.NewGuid():N}.tmp");
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(output))
            {
                writer.Write(Magic); writer.Write(pixels.Size.Width); writer.Write(pixels.Size.Height); writer.Write(pixels.Bgra.Length);
                writer.Write(SHA256.HashData(pixels.Bgra)); writer.Write(pixels.Bgra); output.Flush(true);
            }
            token.ThrowIfCancellationRequested(); File.Move(temporary, path, true);
            var now = DateTime.UtcNow.Ticks;
            if (now - Interlocked.Read(ref _lastPrune) > TimeSpan.FromMinutes(10).Ticks) { Interlocked.Exchange(ref _lastPrune, now); Prune(token); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        finally
        {
            try { if (temporary is not null) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
    private string CachePath(string key)
    {
        if (key.Length != 64 || key.Any(c => !char.IsAsciiHexDigit(c))) throw new ArgumentException("Invalid thumbnail key.");
        return Path.Combine(_directory, "thumb-" + key + ".pvthumb");
    }
    private bool SafeDirectory()
    {
        for (DirectoryInfo? current = new(_directory); current is not null; current = current.Parent)
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }
    private static bool Owned(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        using var input = File.OpenRead(path); var bytes = new byte[8]; return input.Read(bytes) == 8 && bytes.AsSpan().SequenceEqual(Magic);
    }
    private void Prune(CancellationToken token)
    {
        var files = new DirectoryInfo(_directory).EnumerateFiles("thumb-*.pvthumb").Where(f => f.Name.Length == 78 && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(f => f.LastWriteTimeUtc).ToArray(); long size = 0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested(); if (!Owned(file.FullName)) continue;
            size += file.Length;
            if (size > Budget || DateTime.UtcNow - file.LastWriteTimeUtc > TimeSpan.FromDays(30)) file.Delete();
        }
    }
}
