using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class UpdateSettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-update-settings-").FullName;
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    { public bool IsPortable => true; public string CacheDirectory => SettingsDirectory; public string LogsDirectory => SettingsDirectory; }
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task V8MigrationHasNoSidecarsAndStartupChoiceAndUnknownFieldsSurviveReload()
    {
        const string original = """{"schemaVersion":8,"viewer":{"smooth":true},"unrelated":12}""";
        var file = Path.Combine(_folder, "settings.ini"); var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(file, original, token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(token);
        Assert.Equal(SettingsLoadState.Migrated, result.State); Assert.True(result.Settings.Updates.CheckOnStartup);
        Assert.Equal(new[] { file }, Directory.GetFiles(_folder));
        await store.SaveAsync(result.Settings with { Updates = result.Settings.Updates with { CheckOnStartup = false } }, token);
        using var again = new SettingsStore(new Paths(_folder));
        var reloaded = await again.LoadAsync(token);
        Assert.Equal(SettingsLoadState.Loaded, reloaded.State); Assert.False(reloaded.Settings.Updates.CheckOnStartup);
        Assert.True(reloaded.Settings.Viewer.Smooth); Assert.Equal(12, reloaded.Settings.Extra!["unrelated"].GetInt32());
    }

    [Fact]
    public async Task InvalidUpdateBooleanDoesNotResetOtherPreferencesOrUnknownUpdateFields()
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(_folder, "settings.ini"), """{"schemaVersion":9,"updates":{"checkOnStartup":"invalid","future":42},"export":{"jpegQuality":78}}""", token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(token);
        Assert.True(result.Settings.Updates.CheckOnStartup); Assert.Equal(78, result.Settings.Export.JpegQuality);
        Assert.Equal(42, result.Settings.Updates.Extra!["future"].GetInt32());
        Assert.Contains(result.Issues, i => i.Key == "updates.checkOnStartup");
    }
}
