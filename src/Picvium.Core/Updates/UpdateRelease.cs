using System.Text.Json;
using System.Text.RegularExpressions;

namespace Picvium.Core.Updates;

public sealed record UpdateAsset(string Name, Uri Url, long Size, string Sha256);
public enum UpdatePackageKind { Portable, Installed }
public sealed record UpdateRelease(Version Version, string Tag, string Notes, UpdateAsset? Asset, string? Problem)
{
    public UpdatePackageKind PackageKind { get; init; }
    public const string Repository = "deuxdoom/PICVIUM";
    public const long MaximumDownload = 512L * 1024 * 1024;
    public static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    public static readonly Uri Releases = new($"https://github.com/{Repository}/releases");
    public Uri Page => new($"{Releases}/tag/{Tag}");

    public static Version ParseVersion(string text)
    {
        if (string.IsNullOrEmpty(text) || !Regex.IsMatch(text, @"^v?(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Invalid stable release version.");
        return System.Version.Parse(text.TrimStart('v'));
    }

    public static string PackageName(Version version, UpdatePackageKind kind = UpdatePackageKind.Portable)
        => $"PICVIUM_v{version.Major}{version.Minor}{version.Build}" + (kind switch
        { UpdatePackageKind.Portable => "_Portable.zip", UpdatePackageKind.Installed => "_Setup.exe", _ => throw new InvalidDataException("Invalid package kind.") });
    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    public static UpdateRelease? Parse(string json, Version current, UpdatePackageKind kind = UpdatePackageKind.Portable)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            var version = ParseVersion(tag);
            if (version <= current) return null;
            var notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString()! : "";
            if (notes.Length > 65536) notes = notes[..65536];
            var expectedName = PackageName(version, kind);
            var matching = root.GetProperty("assets").EnumerateArray().Where(a =>
                a.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == expectedName).ToArray();
            if (matching.Length != 1) return new(version, tag, notes, null, "asset") { PackageKind = kind };
            var item = matching[0];
            var url = $"https://github.com/{Repository}/releases/download/{tag}/{expectedName}";
            if (item.GetProperty("state").GetString() != "uploaded" || item.GetProperty("browser_download_url").GetString() != url
                || !item.GetProperty("size").TryGetInt64(out var size) || size <= 0 || size > MaximumDownload)
                return new(version, tag, notes, null, "asset") { PackageKind = kind };
            var digest = item.TryGetProperty("digest", out var hash) && hash.ValueKind == JsonValueKind.String ? hash.GetString() : null;
            if (digest is null || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsHash(digest[7..]))
                return new(version, tag, notes, null, "digest") { PackageKind = kind };
            return new(version, tag, notes, new(expectedName, new Uri(url), size, digest[7..].ToUpperInvariant()), null) { PackageKind = kind };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("Invalid GitHub release response.", ex); }
    }
}
