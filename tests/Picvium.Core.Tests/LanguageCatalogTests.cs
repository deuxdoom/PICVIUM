using System.Globalization;
using System.Text;
using Picvium.Core.Localization;
using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class LanguageCatalogTests : IDisposable
{
    private static readonly Dictionary<string, string> Reference = new()
    {
        ["menu.file"] = "파일(_F)", ["status.saved"] = "저장했습니다: {0} ({1})", ["info.none"] = "없음",
    };

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    [Theory]
    [InlineData("ko", "Korean.lang")]
    [InlineData("en", "English.lang")]
    [InlineData("es", "Spanish.lang")]
    [InlineData("ja", "Japanese.lang")]
    [InlineData("zh-Hans", "SimplifiedChinese.lang")]
    [InlineData("zh-Hant", "TraditionalChinese.lang")]
    [InlineData("fr", "French.lang")]
    [InlineData("it", "Italian.lang")]
    [InlineData("ru", "Russian.lang")]
    public async Task FullLanguageFilenameLoadsJsonAndLegacyNamesAreIgnored(string code, string fileName)
    {
        var folder = Directory.CreateTempSubdirectory("picvium-catalog-name-").FullName;
        var token = TestContext.Current.CancellationToken;
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new { language = code, strings = new Dictionary<string, string> { ["menu.file"] = "Language file" } });
            await File.WriteAllTextAsync(Path.Combine(folder, code + ".json"), json, token);
            await File.WriteAllTextAsync(Path.Combine(folder, code + ".lang"), json, token);
            Assert.Equal(fileName, Languages.Get(code).FileName);
            await Assert.ThrowsAsync<LanguageCatalogException>(() => LanguageCatalog.LoadAsync(folder, code, null, new List<CatalogIssue>(), token));
            await File.WriteAllTextAsync(Path.Combine(folder, fileName), json, token);
            var catalog = await LanguageCatalog.LoadAsync(folder, code, null, new List<CatalogIssue>(), token);
            Assert.Equal(code, catalog.Code);
            Assert.Equal("Language file", catalog.Strings["menu.file"]);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ValidCatalogKeepsGoodEntriesAndFallsBackOnlyForBadOnes()
    {
        var issues = new List<CatalogIssue>();
        var catalog = LanguageCatalog.Parse(Json("""
            {"language":"en","name":"English","strings":{"menu.file":"_File","status.saved":"Saved: {1}","unknown.key":"x","Bad Key":"y"}}
            """), "en", Reference, issues);
        Assert.Equal("_File", catalog.Strings["menu.file"]);
        Assert.False(catalog.Strings.ContainsKey("status.saved")); // placeholder {0} missing
        Assert.False(catalog.Strings.ContainsKey("unknown.key"));
        Assert.Contains(issues, i => i.Key == "status.saved" && i.Reason.StartsWith("Placeholders", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Key == "unknown.key");
        Assert.Contains(issues, i => i.Key == "Bad Key");
        Assert.Contains(issues, i => i.Key == "info.none" && i.Reason.StartsWith("Missing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("[]")]
    [InlineData("""{"language":"fr","strings":{}}""")]
    [InlineData("""{"language":"en"}""")]
    [InlineData("""{"language":"en","strings":{"menu.file":"a","menu.file":"b"}}""")]
    public void DamagedFilesAreRejectedAsAWhole(string text)
        => Assert.Throws<LanguageCatalogException>(() => LanguageCatalog.Parse(Json(text), "en", Reference, new List<CatalogIssue>()));

    [Fact]
    public void BoundsAndControlCharactersAreEnforced()
    {
        var large = new byte[LanguageCatalog.MaximumBytes + 1];
        Assert.Throws<LanguageCatalogException>(() => LanguageCatalog.Parse(large, "en", null, new List<CatalogIssue>()));
        Assert.Throws<LanguageCatalogException>(() => LanguageCatalog.Parse(Json("{}"), "de", null, new List<CatalogIssue>()));
        var issues = new List<CatalogIssue>();
        var bom = Encoding.UTF8.GetPreamble().Concat(Json("{\"language\":\"en\",\"strings\":{\"menu.file\":\"a\\u0007b\",\"info.none\":\"None\\nok\"}}")).ToArray();
        var catalog = LanguageCatalog.Parse(bom, "en", null, issues);
        Assert.False(catalog.Strings.ContainsKey("menu.file"));
        Assert.Equal("None\nok", catalog.Strings["info.none"]);
    }

    [Fact]
    public void LocalizerFallsBackSelectedThenEnglishThenSourceAndNeverThrowsOnFormat()
    {
        var source = LanguageCatalog.Parse(Json("""{"language":"ko","strings":{"a":"가","b":"나 {0}","c":"다"}}"""), "ko", null, new List<CatalogIssue>());
        var english = LanguageCatalog.Parse(Json("""{"language":"en","strings":{"a":"A","b":"B {0}"}}"""), "en", source.Strings, new List<CatalogIssue>());
        var french = LanguageCatalog.Parse(Json("""{"language":"fr","strings":{"a":"Fa"}}"""), "fr", source.Strings, new List<CatalogIssue>());
        var localizer = new Localizer(source, english);
        var changes = 0;
        localizer.Changed += (_, _) => changes++;
        Assert.Equal("가", localizer["a"]);
        localizer.Apply(french);
        Assert.Equal(1, changes);
        Assert.Equal(("Fa", "B 7", "다", "missing.key"), (localizer["a"], localizer.Format("b", 7), localizer["c"], localizer["missing.key"]));
        Assert.Equal("B {0}", localizer.Format("b")); // too few arguments: shown as written, no exception
        Assert.Throws<ArgumentException>(() => new Localizer(english));
    }

    [Theory]
    [InlineData(null, "ko-KR", "ko")]
    [InlineData(null, "en-US", "en")]
    [InlineData(null, "es-MX", "es")]
    [InlineData(null, "ja-JP", "ja")]
    [InlineData(null, "zh-CN", "zh-Hans")]
    [InlineData(null, "zh-SG", "zh-Hans")]
    [InlineData(null, "zh-TW", "zh-Hant")]
    [InlineData(null, "zh-HK", "zh-Hant")]
    [InlineData(null, "fr-CA", "fr")]
    [InlineData(null, "it-IT", "it")]
    [InlineData(null, "ru-RU", "ru")]
    [InlineData(null, "de-DE", "en")]
    [InlineData(null, "pt-BR", "en")]
    [InlineData("ja", "ko-KR", "ja")]
    [InlineData("xx", "fr-FR", "fr")]
    public void SavedChoiceOrOsLanguageSelectsASupportedLanguage(string? saved, string culture, string expected)
        => Assert.Equal(expected, Languages.Resolve(saved, CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void PlaceholderParsingRejectsStrayBraces()
    {
        Assert.Equal([0, 1], LanguageCatalog.Placeholders("{0} and {1} {{literal}}")!.ToArray());
        Assert.Null(LanguageCatalog.Placeholders("broken {0"));
        Assert.Null(LanguageCatalog.Placeholders("{name}"));
    }

    // Settings schema 5 (appearance.language).
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-language-").FullName;
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => true;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }
    private string FilePath => Path.Combine(_folder, "settings.ini");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task V4MigrationFollowsTheOsLanguageWithoutSidecars()
    {
        const string original = """{"schemaVersion":4,"appearance":{"showToolbar":false},"window":{"maximized":true}}""";
        await File.WriteAllTextAsync(FilePath, original, Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Migrated, result.State);
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        Assert.Null(result.Settings.Appearance.Language);
        Assert.False(result.Settings.Appearance.ShowToolbar);
        Assert.True(result.Settings.Window.Maximized);
        await store.SaveAsync(result.Settings with { Appearance = result.Settings.Appearance with { Language = "zh-Hant" } }, Token);
        using var reload = new SettingsStore(new Paths(_folder));
        Assert.Equal("zh-Hant", (await reload.LoadAsync(Token)).Settings.Appearance.Language);
    }

    [Theory]
    [InlineData("\"klingon\"")]
    [InlineData("42")]
    [InlineData("\"ZH-HANT\"")]
    public async Task UnsupportedLanguageFallsBackAloneToTheOsLanguage(string value)
    {
        await File.WriteAllTextAsync(FilePath, $$$"""{"schemaVersion":5,"appearance":{"language":{{{value}}},"showStatusBar":false}}""", Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Null(result.Settings.Appearance.Language);
        Assert.False(result.Settings.Appearance.ShowStatusBar);
        Assert.Contains(result.Issues, i => i.Key == "appearance.language");
    }
}
