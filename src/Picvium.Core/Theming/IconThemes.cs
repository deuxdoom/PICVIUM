using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Picvium.Core.Theming;

/// <summary>An installed toolbar icon theme: a .theme ZIP file (or a legacy folder/archive) under themes/.</summary>
public sealed record IconThemeInfo(string Id, string Name, IReadOnlyDictionary<string, string> LocalizedNames, string? Author,
    string? Version, string? License, string Location, bool IsArchive)
{
    /// <summary>The name in the given UI language, else the manifest's own name.</summary>
    public string DisplayName(string language) => LocalizedNames.TryGetValue(language, out var name) ? name : Name;
}

/// <summary>One icon file read from a theme: its bytes and whether it is SVG (otherwise PNG).</summary>
public sealed record IconThemeFile(byte[] Data, bool IsSvg);

/// <summary>
/// Toolbar icon themes made by anyone, like Total Commander or WinRAR themes. A .theme ZIP archive holds
/// <c>theme.json</c> and one SVG or PNG per command: <c>&lt;command id&gt;.svg</c> /
/// <c>.png</c>, or the file named in the manifest's <c>icons</c> map. Everything is untrusted and bounded; a damaged or
/// missing icon falls back to the built-in one, a damaged manifest hides the theme.
/// </summary>
public static class IconThemes
{
    public const string DefaultId = "default";
    public const string ManifestName = "theme.json";
    public const string FileExtension = ".theme";
    public const int MaxManifestBytes = 64 * 1024;
    public const int MaxIconBytes = 512 * 1024;
    public const int MaxIcons = 256;
    public const int MaxArchiveEntries = 512;
    public const long MaxArchiveBytes = 32L * 1024 * 1024;
    private static readonly string[] Archives = [FileExtension, ".zip", ".pvtheme"];
    private static readonly Regex Key = new(@"^[A-Za-z][A-Za-z0-9]*(\.[A-Za-z][A-Za-z0-9]*){1,3}$", RegexOptions.CultureInvariant);
    private static readonly Regex File = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,95}\.(svg|png)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Identifier = new(@"^[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}$", RegexOptions.CultureInvariant);

    /// <summary>True for a theme ID a settings file may name.</summary>
    public static bool IsValidId(string? id) => id is not null && Identifier.IsMatch(id) && !id.EndsWith('.');

    /// <summary>
    /// The themes found in <paramref name="roots"/> (earlier roots win on equal IDs), the default theme first, the rest by
    /// name. Within the same root, .theme wins over a legacy folder/archive with the same ID.
    /// A folder or archive without a valid manifest is skipped.
    /// </summary>
    public static IReadOnlyList<IconThemeInfo> Discover(IEnumerable<string> roots)
    {
        var found = new Dictionary<string, IconThemeInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(root).Take(1000).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var path in entries.OrderBy(p => System.IO.File.Exists(p)
                         && Path.GetExtension(p).Equals(FileExtension, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                         .ThenBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
            {
                var archive = System.IO.File.Exists(path);
                if (archive && !Archives.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) continue;
                var id = archive ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
                if (!IsValidId(id) || found.ContainsKey(id)) continue;
                try
                {
                    using var package = Open(path, archive);
                    found[id] = package.Manifest(id);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    System.Diagnostics.Trace.TraceWarning($"Icon theme skipped ({ex.GetType().Name}): {id}");
                }
            }
        }
        return found.Values.OrderBy(t => !t.Id.Equals(DefaultId, StringComparison.OrdinalIgnoreCase))
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    /// <summary>Opens an installed theme to read its icons; dispose it when done.</summary>
    public static IconThemePackage Open(IconThemeInfo theme) => Open(theme.Location, theme.IsArchive);

    private static IconThemePackage Open(string location, bool archive)
        => archive ? IconThemePackage.FromArchive(location) : IconThemePackage.FromFolder(location);

    internal static bool IsKey(string key) => Key.IsMatch(key) && key.Length <= 64;
    internal static bool IsFileName(string name) => File.IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);
}

/// <summary>A theme opened for reading; files are looked up by plain name only (no paths).</summary>
public sealed class IconThemePackage : IDisposable
{
    private readonly string? _folder;
    private readonly ZipArchive? _archive;
    private readonly string _location;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? _icons;

    private IconThemePackage(string? folder, ZipArchive? archive, string location) => (_folder, _archive, _location) = (folder, archive, location);

    internal static IconThemePackage FromFolder(string folder) => new(folder, null, folder);

    internal static IconThemePackage FromArchive(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ZipArchive? zip = null;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (zip.Entries.Count > IconThemes.MaxArchiveEntries) throw new InvalidDataException("Too many archive entries.");
            var package = new IconThemePackage(null, zip, path);
            // Files sit at the top level, or inside one folder (a zipped theme folder).
            var files = zip.Entries.Where(e => e.FullName.Length > 0 && !e.FullName.EndsWith('/')).ToArray();
            var prefixes = files.Select(e => e.FullName.Contains('/') ? e.FullName[..(e.FullName.IndexOf('/') + 1)] : "").Distinct().ToArray();
            var prefix = prefixes is [var single] ? single : "";
            long total = 0;
            foreach (var entry in files)
            {
                var name = entry.FullName[prefix.Length..];
                if (name.Contains('/') || name.Contains('\\')) continue; // deeper paths are ignored, never extracted
                total += entry.Length;
                if (entry.Length > IconThemes.MaxIconBytes && !name.Equals(IconThemes.ManifestName, StringComparison.OrdinalIgnoreCase)
                    || total > IconThemes.MaxArchiveBytes) throw new InvalidDataException("The archive exceeds the theme limits.");
                package._entries.TryAdd(name, entry);
            }
            return package;
        }
        catch { if (zip is not null) zip.Dispose(); else stream.Dispose(); throw; }
    }

    internal IconThemeInfo Manifest(string id)
    {
        var bytes = Read(IconThemes.ManifestName, IconThemes.MaxManifestBytes) ?? throw new InvalidDataException("No theme.json.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format)
            || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var version) || version != 1)
            throw new InvalidDataException("Unsupported theme format.");
        if (root.TryGetProperty("kind", out var kind) && (kind.ValueKind != JsonValueKind.String || kind.GetString() != "icons"))
            throw new InvalidDataException("Not an icon theme.");
        var name = Text(root, "name") ?? throw new InvalidDataException("The theme has no name.");
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("names", out var localized) && localized.ValueKind == JsonValueKind.Object)
            foreach (var property in localized.EnumerateObject().Take(32))
                if (property.Name.Length <= 16 && Clean(property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null) is { } text)
                    names[property.Name] = text;
        _icons = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("icons", out var icons))
        {
            if (icons.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid icons map.");
            foreach (var property in icons.EnumerateObject())
            {
                if (_icons.Count >= IconThemes.MaxIcons) throw new InvalidDataException("Too many icons.");
                // Bad entries are skipped one by one; the command then uses its file-name convention or the built-in icon.
                if (IconThemes.IsKey(property.Name) && property.Value.ValueKind == JsonValueKind.String
                    && property.Value.GetString() is { } file && IconThemes.IsFileName(file))
                    _icons[property.Name] = file;
            }
        }
        return new IconThemeInfo(id, name, names, Text(root, "author"), Text(root, "version"), Text(root, "license"), _location, _archive is not null);
    }

    /// <summary>The icon for a command ID (or state key such as <c>view.playPause.pause</c>), or null when the theme has none.</summary>
    public IconThemeFile? TryRead(string key)
    {
        if (!IconThemes.IsKey(key)) return null;
        if (_icons is null) Manifest("");
        string[] candidates = _icons!.TryGetValue(key, out var mapped) ? [mapped] : [key + ".svg", key + ".png"];
        foreach (var file in candidates)
            if (Read(file, IconThemes.MaxIconBytes) is { } data)
                return new IconThemeFile(data, file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
        return null;
    }

    private byte[]? Read(string name, int limit)
    {
        if (!name.Equals(IconThemes.ManifestName, StringComparison.OrdinalIgnoreCase) && !IconThemes.IsFileName(name)) return null;
        Stream? source = null;
        try
        {
            if (_archive is not null)
            {
                if (!_entries.TryGetValue(name, out var entry)) return null;
                if (entry.Length > limit) throw new InvalidDataException("A theme file exceeds its limit.");
                source = entry.Open();
            }
            else
            {
                var path = Path.Combine(_folder!, name);
                if (!System.IO.File.Exists(path)) return null;
                source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (source.Length > limit) throw new InvalidDataException("A theme file exceeds its limit.");
            }
            // Bounded copy: an archive entry may claim a smaller size than it inflates to.
            using var copy = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                if (copy.Length + read > limit) throw new InvalidDataException("A theme file exceeds its limit.");
                copy.Write(buffer, 0, read);
            }
            return copy.ToArray();
        }
        finally { source?.Dispose(); }
    }

    private static string? Text(JsonElement root, string property)
        => root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? Clean(value.GetString()) : null;

    private static string? Clean(string? text)
    {
        if (text is null) return null;
        var clean = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? null : clean.Length > 64 ? clean[..64] : clean;
    }

    public void Dispose() => _archive?.Dispose();
}
