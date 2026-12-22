using System.IO.Compression;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Picvium.Core.Updates;

public sealed record PackageFile(string Path, long Size, string Sha256);
public sealed record PackageManifest(int SchemaVersion, string Version, IReadOnlyList<PackageFile> Files);

public static class UpdatePackage
{
    public const string ManifestPath = "lib/update-manifest.json";
    public const int MaximumEntries = 4096;
    public const long MaximumExtracted = 2L * 1024 * 1024 * 1024;
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static bool IsOwnedPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 240 || path.Contains('\\') || path.StartsWith('/') || path.EndsWith('/')) return false;
        foreach (var part in path.Split('/'))
        {
            if (part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Any(c => c < 32 || "<>:\"|?*".Contains(c))) return false;
            var stem = part.Split('.')[0].ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && (stem[3] is >= '0' and <= '9' or '¹' or '²' or '³')) return false;
        }
        // Custom themes and portable/user settings are outside package ownership.
        return path == "Picvium.exe" || path.StartsWith("lib/", StringComparison.Ordinal)
            || path.StartsWith("lang/", StringComparison.Ordinal) || path.StartsWith("fonts/", StringComparison.Ordinal)
            || path.StartsWith("licenses/", StringComparison.Ordinal) || path.StartsWith("themes/default/", StringComparison.Ordinal)
            || path is "themes/default.theme" or "themes/README.txt";
    }

    public static string Inside(string root, string relative)
    {
        var fullRoot = System.IO.Path.GetFullPath(root);
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullRoot, relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        if (!path.StartsWith(fullRoot.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Path escapes update folder.");
        RejectLinks(path);
        return path;
    }

    public static void RejectLinks(string path)
    {
        for (var item = new FileInfo(System.IO.Path.GetFullPath(path)) as FileSystemInfo; item is not null;)
        {
            // Attributes sees dangling links too; Exists alone would follow the link.
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0 && (int)item.Attributes != -1)
                throw new InvalidDataException("Linked update path is not allowed.");
            var parent = System.IO.Path.GetDirectoryName(item.FullName);
            item = parent is null ? null : new DirectoryInfo(parent);
        }
    }

    public static PackageManifest ReadManifest(Stream input, Version expected, bool allowLegacyLanguageFiles = false)
    {
        using var bytes = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = input.Read(buffer)) != 0)
        { if (bytes.Length + read > 2 * 1024 * 1024) throw new InvalidDataException("Manifest is too large."); bytes.Write(buffer, 0, read); }
        PackageManifest manifest;
        try { manifest = JsonSerializer.Deserialize<PackageManifest>(bytes.ToArray(), JsonOptions) ?? throw new InvalidDataException("Empty manifest."); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid manifest.", ex); }
        if (manifest.SchemaVersion != 1 || UpdateRelease.ParseVersion(manifest.Version) != expected || manifest.Files is null || manifest.Files.Count is 0 or > MaximumEntries)
            throw new InvalidDataException("Invalid manifest version or file count.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long size = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null || !IsOwnedPath(file.Path) || file.Path.Equals(ManifestPath, StringComparison.OrdinalIgnoreCase)
                || !paths.Add(file.Path) || file.Size < 0 || file.Size > MaximumExtracted || !UpdateRelease.IsHash(file.Sha256))
                throw new InvalidDataException("Invalid manifest file.");
            size += file.Size;
            if (size > MaximumExtracted) throw new InvalidDataException("Package is too large.");
        }
        string[] required = ["Picvium.exe", "lib/libSkiaSharp.dll"];
        var hasLanguages = paths.Contains("lang/Korean.lang") && paths.Contains("lang/English.lang")
            || allowLegacyLanguageFiles && paths.Contains("lang/ko.json") && paths.Contains("lang/en.json");
        if (required.Any(p => !paths.Contains(p)) || !hasLanguages || !paths.Any(p => p.StartsWith("lib/dotnet/host/fxr/", StringComparison.Ordinal))
            || !paths.Any(p => p.StartsWith("lib/dotnet/shared/Microsoft.NETCore.App/", StringComparison.Ordinal)))
            throw new InvalidDataException("Incomplete Windows package.");
        // A file cannot be the parent of another file, even on a case-sensitive host.
        foreach (var path in paths)
        {
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                if (paths.Contains(path[..slash])) throw new InvalidDataException("Conflicting package paths.");
        }
        return manifest;
    }

    public static PackageManifest Extract(string zipPath, string destination, UpdateRelease release, CancellationToken token)
    {
        if (release.PackageKind != UpdatePackageKind.Portable) throw new InvalidDataException("Installer packages cannot enter a portable transaction.");
        var asset = release.Asset ?? throw new InvalidDataException("No verified package.");
        RejectLinks(zipPath); RejectLinks(destination);
        using var zipFile = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (zipFile.Length != asset.Size || !Convert.ToHexString(SHA256.HashData(zipFile)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Package SHA-256 mismatch.");
        zipFile.Position = 0;
        PreflightDirectory(zipFile);
        zipFile.Position = 0;
        using var zip = new ZipArchive(zipFile, ZipArchiveMode.Read);
        if (zip.Entries.Count is 0 or > MaximumEntries) throw new InvalidDataException("Too many package entries.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase); long total = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            // Publish produces files only. No directory, Unix special file or link entries are accepted.
            var type = (entry.ExternalAttributes >> 16) & 0xF000;
            if (!IsOwnedPath(entry.FullName) || (type != 0 && type != 0x8000) || (entry.ExternalAttributes & 0x400) != 0
                || !entries.TryAdd(entry.FullName, entry) || entry.Length < 0 || (total += entry.Length) > MaximumExtracted)
                throw new InvalidDataException("Unsafe package entry.");
        }
        if (!entries.TryGetValue(ManifestPath, out var manifestEntry)) throw new InvalidDataException("Missing package manifest.");
        using var manifestStream = manifestEntry.Open();
        var manifest = ReadManifest(manifestStream, release.Version);
        if (entries.Count != manifest.Files.Count + 1 || manifest.Files.Any(f => !entries.TryGetValue(f.Path, out var e)
                || e.FullName != f.Path || e.Length != f.Size)) throw new InvalidDataException("Package differs from manifest.");
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("Staging folder already exists.");
        Directory.CreateDirectory(destination);
        try
        {
            foreach (var file in manifest.Files.Append(new(ManifestPath, manifestEntry.Length, "")))
            {
                token.ThrowIfCancellationRequested();
                var path = Inside(destination, file.Path);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                using var input = entries[file.Path].Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[131072]; long received = 0; int read;
                while ((read = input.Read(buffer)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    if ((received += read) > file.Size) throw new InvalidDataException("Expanded file exceeded manifest size.");
                    output.Write(buffer, 0, read); hash.AppendData(buffer, 0, read);
                }
                if (received != file.Size || file.Path != ManifestPath && !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expanded file hash mismatch.");
            }
            VerifyExecutable(Inside(destination, "Picvium.exe"));
            return manifest;
        }
        catch { Directory.Delete(destination, true); throw; }
    }

    public static void VerifyDirectory(string root, PackageManifest manifest, CancellationToken token)
    {
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            using var input = File.OpenRead(Inside(root, file.Path));
            if (input.Length != file.Size || !Convert.ToHexString(SHA256.HashData(input)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Installed file hash mismatch.");
        }
        VerifyExecutable(Inside(root, "Picvium.exe"));
    }

    public static void VerifyExecutable(string path)
    {
        using var input = File.OpenRead(path); using var reader = new BinaryReader(input);
        if (input.Length < 256 || reader.ReadUInt16() != 0x5A4D) throw new InvalidDataException("Not a Windows executable.");
        input.Position = 0x3C; var offset = reader.ReadInt32();
        if (offset < 64 || offset > input.Length - 96) throw new InvalidDataException("Invalid PE header.");
        input.Position = offset;
        if (reader.ReadUInt32() != 0x4550 || reader.ReadUInt16() != 0x8664) throw new InvalidDataException("Not a Windows x64 executable.");
    }

    private static void PreflightDirectory(Stream zip)
    {
        // ZipArchive materializes the entire directory on first access to Entries. Bound it BEFORE that allocation.
        var tail = new byte[(int)Math.Min(zip.Length, 65557)];
        zip.Position = zip.Length - tail.Length; zip.ReadExactly(tail);
        for (var offset = tail.Length - 22; offset >= 0; offset--)
        {
            var end = tail.AsSpan(offset);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054B50 || 22 + BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != end.Length) continue;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            var start = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) != count
                || count is 0 or > MaximumEntries || size > 4 * 1024 * 1024 || (long)start + size != zip.Length - tail.Length + offset)
                throw new InvalidDataException("Unsupported or oversized ZIP directory.");
            zip.Position = start; var directory = new byte[(int)size]; zip.ReadExactly(directory);
            var position = 0; var actualCount = 0;
            while (position < directory.Length)
            {
                var header = directory.AsSpan(position);
                if (++actualCount > MaximumEntries || header.Length < 46 || BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x02014B50)
                    throw new InvalidDataException("Invalid ZIP directory.");
                var length = 46 + BinaryPrimitives.ReadUInt16LittleEndian(header[28..])
                    + BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
                if (length > header.Length) throw new InvalidDataException("Truncated ZIP directory.");
                position += length;
            }
            if (actualCount != count) throw new InvalidDataException("ZIP directory count mismatch.");
            return;
        }
        throw new InvalidDataException("Missing ZIP directory.");
    }
}
