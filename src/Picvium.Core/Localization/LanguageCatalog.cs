using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Picvium.Core.Localization;

/// <summary>A supported UI language: stable setting code, its own name, and a full-name file in lang/.</summary>
public sealed record LanguageInfo(string Code, string NativeName, string FileName);

/// <summary>The nine UI languages (AGENTS.md product rules) and how a setting or the OS language selects one.</summary>
public static class Languages
{
    /// <summary>The authoring language; its catalog is the complete reference for keys and placeholders.</summary>
    public const string Source = "ko";

    /// <summary>Used for an OS language Picvium does not offer.</summary>
    public const string Fallback = "en";

    public static IReadOnlyList<LanguageInfo> Supported { get; } = Array.AsReadOnly(new LanguageInfo[]
    {
        new("ko", "한국어", "Korean.lang"), new("en", "English", "English.lang"),
        new("es", "Español", "Spanish.lang"), new("ja", "日本語", "Japanese.lang"),
        new("zh-Hans", "简体中文", "SimplifiedChinese.lang"), new("zh-Hant", "繁體中文", "TraditionalChinese.lang"),
        new("fr", "Français", "French.lang"), new("it", "Italiano", "Italian.lang"), new("ru", "Русский", "Russian.lang"),
    });

    public static bool IsSupported(string? code) => code is not null && Supported.Any(l => l.Code == code);

    public static LanguageInfo Get(string code) => Supported.First(l => l.Code == code);

    /// <summary>The saved choice when it is supported, otherwise the OS UI language (or its parents), otherwise English.</summary>
    public static string Resolve(string? setting, CultureInfo uiCulture)
    {
        if (IsSupported(setting)) return setting!;
        for (var culture = uiCulture; !string.IsNullOrEmpty(culture.Name); culture = culture.Parent)
        {
            var name = culture.Name;
            if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return name.Contains("Hant", StringComparison.OrdinalIgnoreCase) || name is "zh-TW" or "zh-HK" or "zh-MO" ? "zh-Hant" : "zh-Hans";
            if (IsSupported(culture.TwoLetterISOLanguageName)) return culture.TwoLetterISOLanguageName;
        }
        return Fallback;
    }
}

public sealed record CatalogIssue(string Key, string Reason);

public sealed class LanguageCatalogException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One validated lang/&lt;LanguageName&gt;.lang JSON file. The file is bounded and parsed strictly; a damaged file is
/// rejected as a whole, while a single bad entry (wrong placeholders, unknown key) only falls back for that key.
/// </summary>
public sealed partial class LanguageCatalog
{
    public const int MaximumBytes = 1 << 20;
    public const int MaximumEntries = 5000;
    public const int MaximumValueLength = 4000;
    private readonly Dictionary<string, string> _strings;

    private LanguageCatalog(string code, string nativeName, Dictionary<string, string> strings)
    {
        Code = code;
        NativeName = nativeName;
        _strings = strings;
    }

    public string Code { get; }
    public string NativeName { get; }
    public IReadOnlyDictionary<string, string> Strings => _strings;
    public bool TryGet(string key, out string value) => _strings.TryGetValue(key, out value!);

    [GeneratedRegex(@"^[a-z][A-Za-z0-9]*(\.[A-Za-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"\{(\d{1,2})\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();

    /// <summary>The placeholder indices of a value, or null when its braces are not a valid composite format.</summary>
    public static IReadOnlySet<int>? Placeholders(string value)
    {
        var withoutEscapes = value.Replace("{{", "", StringComparison.Ordinal).Replace("}}", "", StringComparison.Ordinal);
        var indices = new SortedSet<int>();
        var rest = PlaceholderPattern().Replace(withoutEscapes, m => { indices.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)); return ""; });
        return rest.Contains('{') || rest.Contains('}') ? null : indices;
    }

    /// <param name="reference">The source-language strings; when given, keys it lacks are ignored and placeholders must match.</param>
    public static LanguageCatalog Parse(ReadOnlySpan<byte> utf8, string expectedCode, IReadOnlyDictionary<string, string>? reference, ICollection<CatalogIssue> issues)
    {
        if (!Languages.IsSupported(expectedCode)) throw new LanguageCatalogException($"Unsupported language code: {expectedCode}");
        if (utf8.Length > MaximumBytes) throw new LanguageCatalogException("The language file exceeds the one MiB limit.");
        if (utf8.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) utf8 = utf8[3..];
        JsonDocument document;
        try { document = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { MaxDepth = 8 }); }
        catch (JsonException ex) { throw new LanguageCatalogException("The language file is not valid JSON.", ex); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new LanguageCatalogException("The language file root must be an object.");
            UniqueNames(root);
            if (!root.TryGetProperty("language", out var language) || language.ValueKind != JsonValueKind.String || language.GetString() != expectedCode)
                throw new LanguageCatalogException($"The language file does not declare \"{expectedCode}\".");
            var nativeName = root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 and <= 64 } text
                ? text : Languages.Get(expectedCode).NativeName;
            if (!root.TryGetProperty("strings", out var strings) || strings.ValueKind != JsonValueKind.Object)
                throw new LanguageCatalogException("The language file has no \"strings\" object.");
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in strings.EnumerateObject())
            {
                if (result.Count >= MaximumEntries) throw new LanguageCatalogException("The language file has too many entries.");
                if (entry.Name.Length > 128 || !KeyPattern().IsMatch(entry.Name)) { issues.Add(new(entry.Name, "Invalid key ignored.")); continue; }
                if (entry.Value.ValueKind != JsonValueKind.String || entry.Value.GetString() is not { } value)
                { issues.Add(new(entry.Name, "Value is not a string; fallback used.")); continue; }
                if (value.Length > MaximumValueLength || value.Any(c => char.IsControl(c) && c is not '\n' and not '\t'))
                { issues.Add(new(entry.Name, "Value is too long or has control characters; fallback used.")); continue; }
                if (reference is not null)
                {
                    if (!reference.TryGetValue(entry.Name, out var source)) { issues.Add(new(entry.Name, "Unknown key ignored.")); continue; }
                    var expected = Placeholders(source);
                    var actual = Placeholders(value);
                    if (actual is null || expected is null || !actual.SetEquals(expected))
                    { issues.Add(new(entry.Name, "Placeholders differ from the source language; fallback used.")); continue; }
                }
                else if (Placeholders(value) is null) { issues.Add(new(entry.Name, "Invalid placeholder braces; fallback used.")); continue; }
                result[entry.Name] = value;
            }
            if (reference is not null)
                foreach (var missing in reference.Keys.Where(k => !result.ContainsKey(k)))
                    issues.Add(new(missing, "Missing; fallback used."));
            return new(expectedCode, nativeName, result);
        }
    }

    /// <summary>Reads the mapped full-name .lang JSON file with the size bound enforced before reading.</summary>
    public static async Task<LanguageCatalog> LoadAsync(string directory, string code, IReadOnlyDictionary<string, string>? reference,
        ICollection<CatalogIssue> issues, CancellationToken cancellationToken = default)
    {
        if (!Languages.IsSupported(code)) throw new LanguageCatalogException($"Unsupported language code: {code}");
        var fileName = Languages.Get(code).FileName;
        var path = Path.Combine(directory, fileName);
        byte[] bytes;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            if (stream.Length > MaximumBytes) throw new LanguageCatalogException("The language file exceeds the one MiB limit.");
            bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LanguageCatalogException($"The language file {fileName} could not be read.", ex);
        }
        return Parse(bytes, code, reference, issues);
    }

    private static void UniqueNames(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new LanguageCatalogException("Duplicate key: " + property.Name);
                UniqueNames(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) UniqueNames(item);
    }
}

/// <summary>
/// The active catalog with its fallbacks (selected → English → source), swapped atomically as a whole.
/// Formatting never throws: a broken template shows as written.
/// </summary>
public sealed class Localizer
{
    private sealed record State(LanguageCatalog Current, LanguageCatalog? English, LanguageCatalog Source);
    private State _state;

    public Localizer(LanguageCatalog source, LanguageCatalog? english = null)
    {
        if (source.Code != Languages.Source) throw new ArgumentException("The source catalog must be the source language.", nameof(source));
        _state = new(source, english, source);
    }

    public LanguageCatalog Current => _state.Current;
    public LanguageCatalog Source => _state.Source;
    public LanguageCatalog? English => _state.English;
    public event EventHandler? Changed;

    public void Apply(LanguageCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _state = _state with { Current = catalog };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public string this[string key]
    {
        get
        {
            var state = _state;
            return state.Current.TryGet(key, out var value) || (state.English?.TryGet(key, out value) ?? false)
                || state.Source.TryGet(key, out value) ? value : key;
        }
    }

    public string Format(string key, params object?[] args)
    {
        var template = this[key];
        try { return string.Format(CultureInfo.InvariantCulture, template, args); }
        catch (FormatException) { return template; }
    }
}
