using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Threading;
using Picvium.App.Platform;
using Picvium.Core.Localization;

namespace Picvium.App.Localization;

/// <summary>
/// Loads lang/&lt;LanguageName&gt;.lang JSON beside the executable and its UI fonts, off the UI
/// thread, then switches both in one UI-thread step. A missing or damaged file leaves the current language in place.
/// </summary>
internal static class LanguageService
{
    /// <summary>The language catalogs shipped beside the executable; replaced in tests.</summary>
    public static string LanguageDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "lang");

    public static string Current => Strings.Localizer.Current.Code;

    private static IReadOnlySet<string> _available = new HashSet<string>([Languages.Source, Languages.Fallback]);

    /// <summary>A catalog for the language exists in lang/ (Korean and English are also embedded), as of the last scan.</summary>
    public static bool IsAvailable(string code) => _available.Contains(code);

    /// <summary>Looks for the shipped catalogs once, off the UI thread.</summary>
    public static async Task ScanAsync()
    {
        var directory = LanguageDirectory;
        _available = await Task.Run(() => Languages.Supported
            .Where(l => l.Code is Languages.Source or Languages.Fallback || File.Exists(Path.Combine(directory, l.FileName)))
            .Select(l => l.Code)
            .ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Reads and validates a catalog on a worker; the embedded copy stands in only for Korean/English.</summary>
    public static async Task<LanguageCatalog> LoadAsync(string code, CancellationToken cancellationToken = default)
    {
        var reference = Strings.Localizer.Source.Strings;
        var issues = new List<CatalogIssue>();
        try
        {
            var catalog = await Task.Run(() => LanguageCatalog.LoadAsync(LanguageDirectory, code, reference, issues, cancellationToken), cancellationToken);
            foreach (var issue in issues.Where(i => !i.Reason.StartsWith("Missing", StringComparison.Ordinal)))
                Trace.TraceWarning($"Language {code} {issue.Key}: {issue.Reason}");
            var missing = issues.Count(i => i.Reason.StartsWith("Missing", StringComparison.Ordinal));
            if (missing > 0) Trace.TraceWarning($"Language {code}: {missing} strings fall back.");
            return catalog;
        }
        catch (LanguageCatalogException) when (code == Languages.Source)
        {
            return Strings.Localizer.Source;
        }
        catch (LanguageCatalogException) when (code == Languages.Fallback && Strings.Localizer.English is { } english)
        {
            return english;
        }
    }

    /// <summary>Loads <paramref name="code"/> and its fonts, then applies both together on the UI thread.</summary>
    public static async Task ApplyAsync(string code, CancellationToken cancellationToken = default)
    {
        var catalog = await LoadAsync(code, cancellationToken);
        await UiFonts.EnsureAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Dispatcher.UIThread.VerifyAccess();
        UiFonts.Apply(code);
        Strings.Localizer.Apply(catalog);
    }
}

/// <summary>
/// UI fonts. The bundled SUIT (fonts/ beside the executable, SIL OFL 1.1) draws Korean and English. It has no accented
/// Latin, Cyrillic, kana or Han characters, so the other languages use the operating system's own sans-serif for all
/// of their text instead of mixing two designs in one word. Text is drawn without hinting (user instruction).
/// </summary>
internal static class UiFonts
{
    public static readonly Uri CollectionKey = new("fonts:Picvium");
    public const string ResourceKey = "UiFontFamily";
    private const string Bundled = "fonts:Picvium#SUIT";
    private static readonly string[] Files = ["SUIT-Regular.otf", "SUIT-SemiBold.otf"];
    // One collection per font manager: a new Avalonia platform instance (tests) starts without the fonts.
    private static PicviumFontCollection? _collection;
    private static FontManager? _manager;
    private static readonly HashSet<string> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The bundled font files; replaced in tests.</summary>
    public static string FontDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "fonts");

    private sealed class PicviumFontCollection : FontCollectionBase
    {
        public override Uri Key => CollectionKey;
    }

    /// <summary>Primary family first; characters it lacks fall through to the next family, then to the OS default.</summary>
    public static string FamilyName(string code)
    {
        var system = SystemFontFamilies.For(code);
        var families = !IsReady ? system : code is "ko" or "en" ? system.Prepend(Bundled) : system.Append(Bundled);
        // The OS default font closes every list, so text never fails to resolve a typeface.
        return string.Join(", ", families.Append("$Default"));
    }

    /// <summary>The bundled files loaded; without them every language uses the OS fonts.</summary>
    public static bool IsReady => ReferenceEquals(_manager, FontManager.Current) && Files.All(Loaded.Contains);

    public static async Task EnsureAsync(CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!ReferenceEquals(_manager, FontManager.Current))
        {
            _manager = FontManager.Current;
            _collection = new PicviumFontCollection();
            _manager.AddFontCollection(_collection);
            Loaded.Clear();
        }
        var collection = _collection!;
        var missing = Files.Where(f => !Loaded.Contains(f)).ToArray();
        if (missing.Length == 0) return;
        var data = await Task.Run(() => missing.Select(name =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var path = Path.Combine(FontDirectory, name);
                return (name, (byte[]?)FontFile.Read(path, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Trace.TraceWarning($"UI font {name} unavailable: {ex.Message}");
                return (name, null);
            }
        }).ToArray(), cancellationToken);
        if (!ReferenceEquals(collection, _collection)) return; // the platform was replaced meanwhile
        foreach (var (name, bytes) in data)
        {
            if (bytes is null || Loaded.Contains(name)) continue;
            if (collection.TryAddGlyphTypeface(new MemoryStream(bytes, writable: false), out _)) Loaded.Add(name);
            else Trace.TraceWarning($"UI font {name} could not be read.");
        }
    }

    /// <summary>Switches every window and popup to the language's fonts (a dynamic resource).</summary>
    public static void Apply(string code)
    {
        if (Application.Current is not { } app) return;
        var family = new FontFamily(FamilyName(code));
        // Never hand the UI a family the font manager cannot resolve; the OS default font is the fallback.
        app.Resources[ResourceKey] = FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out _) ? family : FontFamily.Default;
    }

    /// <summary>No hinting for every window, menu and tooltip root (text keeps its designed outlines).</summary>
    public static void DisableHinting(TopLevel root) => TextOptions.SetTextHintingMode(root, TextHintingMode.None);
}
