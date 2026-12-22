using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class ShortcutSettingsTests
{
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => true;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }

    [Fact]
    public async Task MigrationKeepsToolbarAndDistinguishesDefaultFromUnbound()
    {
        var root = Directory.CreateTempSubdirectory("picvium-shortcuts-").FullName;
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var store = new SettingsStore(new Paths(root));
            await File.WriteAllTextAsync(store.FilePath, """{"schemaVersion":13,"toolbar":{"commandIds":["view.zoomIn"]},"future":1}""", token);
            var loaded = await store.LoadAsync(token);
            Assert.Equal(SettingsLoadState.Migrated, loaded.State);
            Assert.Empty(loaded.Settings.Shortcuts);
            var overrides = new Dictionary<string, string> { ["view.zoomIn"] = "Ctrl+K", ["help.shortcuts"] = "", ["future.action"] = "F8" };
            await store.SaveAsync(loaded.Settings with { Shortcuts = overrides }, token);
            using var reader = new SettingsStore(new Paths(root));
            var saved = await reader.LoadAsync(token);
            Assert.Equal(SettingsLoadState.Loaded, saved.State);
            Assert.Equal(14, saved.Settings.SchemaVersion);
            Assert.Equal(overrides, saved.Settings.Shortcuts);
            Assert.Equal("view.zoomIn", Assert.Single(saved.Settings.Toolbar.CommandIds));
            Assert.Equal(1, saved.Settings.Extra!["future"].GetInt32());
            Assert.Single(Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task InvalidValuesDoNotDiscardOtherBindings()
    {
        var root = Directory.CreateTempSubdirectory("picvium-shortcuts-").FullName;
        var token = TestContext.Current.CancellationToken;
        try
        {
            using var store = new SettingsStore(new Paths(root));
            await File.WriteAllTextAsync(store.FilePath,
                """{"schemaVersion":14,"shortcuts":{"bad id":"F7","separator":"F8","nav.next":false,"nav.prev":"a\nb","file.open":"F4"}}""", token);
            var loaded = await store.LoadAsync(token);
            Assert.Equal("F4", Assert.Single(loaded.Settings.Shortcuts).Value);
            Assert.Equal(4, loaded.Issues.Count);
            await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(loaded.Settings with
                { Shortcuts = new Dictionary<string, string> { ["file.open"] = new string('A', 81) } }, token));
        }
        finally { Directory.Delete(root, true); }
    }
}
