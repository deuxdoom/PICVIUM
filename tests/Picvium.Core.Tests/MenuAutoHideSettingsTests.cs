using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class MenuAutoHideSettingsTests
{
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => false;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }

    [Fact]
    public async Task V12MigratesToVisibleMenusAndPersistsTheOptInWithoutLosingUnknownFields()
    {
        var root = Directory.CreateTempSubdirectory("picvium-menu-settings-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "settings.ini"), """{"schemaVersion":12,"appearance":{"futureAppearance":7},"viewer":{"sort":3},"futureRoot":"keep"}""", TestContext.Current.CancellationToken);
            using var store = new SettingsStore(new Paths(root)); var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(SettingsLoadState.Migrated, loaded.State); Assert.False(loaded.Settings.Appearance.AutoHideMenu);
            await store.SaveAsync(loaded.Settings with { Appearance = loaded.Settings.Appearance with { AutoHideMenu = true } }, TestContext.Current.CancellationToken);
            using var reader = new SettingsStore(new Paths(root)); var saved = await reader.LoadAsync(TestContext.Current.CancellationToken);
            Assert.True(saved.Settings.Appearance.AutoHideMenu); Assert.Equal(3, saved.Settings.Viewer.Sort);
            Assert.Equal(7, saved.Settings.Appearance.Extra!["futureAppearance"].GetInt32()); Assert.Equal("keep", saved.Settings.Extra!["futureRoot"].GetString());
            Assert.Single(Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }
}
