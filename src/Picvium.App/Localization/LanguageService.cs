using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Threading;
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
        await UiFonts.EnsureAsync(code, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Dispatcher.UIThread.VerifyAccess();
        UiFonts.Apply(code);
        Strings.Localizer.Apply(catalog);
    }
}

/// <summary>
/// Bundled UI fonts (fonts/ beside the executable, SIL OFL 1.1): Pretendard for Korean, Pretendard Std for Latin and
/// Cyrillic UI text with Pretendard for Hangul file names, Pretendard JP for Japanese, Noto Sans SC/TC for Chinese.
/// The large CJK files load only when their language is chosen. Text is drawn without hinting (user instruction).
/// </summary>
internal static class UiFonts
{
    public static readonly Uri CollectionKey = new("fonts:Picvium");
    public const string ResourceKey = "UiFontFamily";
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

    private static string[] Files(string code) => code switch
    {
        "ko" => ["Pretendard-Regular.otf", "Pretendard-SemiBold.otf"],
        "ja" => ["PretendardJP-Regular.otf", "PretendardJP-SemiBold.otf"],
        "zh-Hans" => ["PretendardStd-Regular.otf", "PretendardStd-SemiBold.otf", "NotoSansSC-Regular.otf", "NotoSansSC-Bold.otf"],
        "zh-Hant" => ["PretendardStd-Regular.otf", "PretendardStd-SemiBold.otf", "NotoSansTC-Regular.otf", "NotoSansTC-Bold.otf"],
        _ => ["PretendardStd-Regular.otf", "PretendardStd-SemiBold.otf", "Pretendard-Regular.otf", "Pretendard-SemiBold.otf"],
    };

    /// <summary>Primary family first; characters it lacks fall through to the next family, then to the OS fonts.</summary>
    public static string FamilyName(string code) => code switch
    {
        "ko" => "fonts:Picvium#Pretendard",
        "ja" => "fonts:Picvium#Pretendard JP",
        "zh-Hans" => "fonts:Picvium#Pretendard Std, fonts:Picvium#Noto Sans SC",
        "zh-Hant" => "fonts:Picvium#Pretendard Std, fonts:Picvium#Noto Sans TC",
        _ => "fonts:Picvium#Pretendard Std, fonts:Picvium#Pretendard",
    };

    /// <summary>Families whose files loaded; a language whose fonts are missing keeps the OS default font.</summary>
    public static bool IsReady(string code) => ReferenceEquals(_manager, FontManager.Current) && Files(code).All(Loaded.Contains);

    public static async Task EnsureAsync(string code, CancellationToken cancellationToken = default)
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
        var missing = Files(code).Where(f => !Loaded.Contains(f)).ToArray();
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

    /// <summary>Switches every window and popup to the language's fonts (a dynamic resource), if they loaded.</summary>
    public static void Apply(string code)
    {
        if (Application.Current is not { } app) return;
        // The OS default font closes every list, so text never fails to resolve a typeface.
        var family = new FontFamily(FamilyName(code) + ", $Default");
        // Never hand the UI a family the font manager cannot resolve; the OS default font is the fallback.
        app.Resources[ResourceKey] = IsReady(code) && FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out _)
            ? family : FontFamily.Default;
    }

    /// <summary>No hinting for every window, menu and tooltip root (text keeps its designed outlines).</summary>
    public static void DisableHinting(TopLevel root) => TextOptions.SetTextHintingMode(root, TextHintingMode.None);
}
