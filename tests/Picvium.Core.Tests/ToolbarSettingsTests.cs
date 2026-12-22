using System.Text.Json;
using Picvium.Core.Commands;
using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class ToolbarSettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-toolbar-").FullName;
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => true;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private string FilePath => Path.Combine(_folder, "settings.ini");
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task V2MigrationPreservesMetadataAndUnknownToolbarFieldsWithoutSidecars()
    {
        const string original = """
            {"schemaVersion":2,"metadata":{"showSidebar":true},"toolbar":{"commandIds":["edit.resize","separator","unknown.future","file.open"],"showLabels":true,"futureSize":24}}
            """;
        await File.WriteAllTextAsync(FilePath, original, Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SettingsLoadState.Migrated, result.State);
        Assert.Equal(PicviumSettings.CurrentVersion, result.Settings.SchemaVersion);
        Assert.True(result.Settings.Metadata.ShowSidebar);
        Assert.True(result.Settings.Toolbar.ShowLabels);
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        Assert.Equal(new[] { "edit.resize", "separator", "unknown.future", "file.open" }, result.Settings.Toolbar.CommandIds);
        await store.SaveAsync(result.Settings, Token);
        using var current = new SettingsStore(new Paths(_folder));
        var loaded = await current.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Loaded, loaded.State);
        Assert.Contains("unknown.future", loaded.Settings.Toolbar.CommandIds);
        Assert.Equal(24, loaded.Settings.Toolbar.Extra!["futureSize"].GetInt32());
    }

    // T5A-03: v8 adds ai.upscale to the default toolbar; only a toolbar still exactly at the v7 default receives it.
    [Fact]
    public async Task V7DefaultToolbarMigratesThroughHistoricalDefaultsWhileACustomizedOneIsKept()
    {
        Assert.Equal(ToolbarLayout.DefaultIdsV7.Count + 1, ToolbarLayout.DefaultIdsV8.Count);
        Assert.Equal(ToolbarLayout.DefaultIdsV7, ToolbarLayout.DefaultIdsV8.Where(id => id != "ai.upscale"));
        foreach (var (ids, expected) in new[]
                 {
                     (ToolbarLayout.DefaultIdsV7, ToolbarLayout.DefaultIds),
                     (ToolbarLayout.DefaultIdsV7.Where(id => id != "view.smooth").ToArray(), ToolbarLayout.DefaultIdsV7.Where(id => id != "view.smooth").ToArray()),
                 })
        {
            var original = JsonSerializer.Serialize(new { schemaVersion = 7, toolbar = new { commandIds = ids, showLabels = false } });
            await File.WriteAllTextAsync(FilePath, original, Token);
            using var store = new SettingsStore(new Paths(_folder));
            var result = await store.LoadAsync(Token);
            Assert.Equal(SettingsLoadState.Migrated, result.State);
            Assert.Equal(PicviumSettings.CurrentVersion, result.Settings.SchemaVersion);
            Assert.Equal(expected, result.Settings.Toolbar.CommandIds);
            Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public async Task UnchangedOldDefaultsMigrateOnceWithoutSidecarsAndPreserveUnrelatedPreferences(int version)
    {
        var original = JsonSerializer.Serialize(new { schemaVersion = version, viewer = new { smooth = true },
            toolbar = new { commandIds = ToolbarLayout.DefaultIdsV8, showLabels = true, future = 24 } });
        await File.WriteAllTextAsync(FilePath, original, Token);
        using (var store = new SettingsStore(new Paths(_folder)))
        {
            var result = await store.LoadAsync(Token);
            Assert.Equal(SettingsLoadState.Migrated, result.State);
            Assert.Equal(ToolbarLayout.DefaultIds, result.Settings.Toolbar.CommandIds);
            Assert.True(result.Settings.Toolbar.ShowLabels);
            Assert.True(result.Settings.Viewer.Smooth);
            Assert.Equal(24, result.Settings.Toolbar.Extra!["future"].GetInt32());
            Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        }
        using var reloaded = new SettingsStore(new Paths(_folder));
        var again = await reloaded.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Loaded, again.State);
        Assert.Equal(ToolbarLayout.DefaultIds, again.Settings.Toolbar.CommandIds);
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("reordered")]
    [InlineData("empty")]
    public async Task V9CustomizedToolbarIncludingEditingAndMediaChoicesIsNeverReplaced(string kind)
    {
        var ids = kind switch
        {
            "removed" => ToolbarLayout.DefaultIdsV8.Where(id => id != "file.saveAs").ToArray(),
            "reordered" => ToolbarLayout.DefaultIdsV8.Reverse().ToArray(),
            _ => Array.Empty<string>(),
        };
        await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(new { schemaVersion = 9, toolbar = new { commandIds = ids } }), Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Migrated, result.State);
        Assert.Equal(ids, result.Settings.Toolbar.CommandIds);
    }

    [Fact]
    public async Task InvalidDuplicateIdsAreIgnoredWhileSeparatorsAndUnknownIdsArePreserved()
    {
        await File.WriteAllTextAsync(FilePath, """
            {"schemaVersion":3,"toolbar":{"commandIds":["file.open",123,"file.open","separator","separator","old.removed","악성",null],"showLabels":"bad"},"viewer":{"smooth":true}}
            """, Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Equal(new[] { "file.open", "separator", "separator", "old.removed" }, result.Settings.Toolbar.CommandIds);
        Assert.False(result.Settings.Toolbar.ShowLabels);
        Assert.True(result.Settings.Viewer.Smooth);
        Assert.Contains(result.Issues, i => i.Reason.Contains("Duplicate"));
        Assert.Contains(result.Issues, i => i.Key == "toolbar.showLabels");
    }

    [Fact]
    public async Task OversizedListDefaultsAndInvalidSavePreservesPreviousFile()
    {
        await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(new { schemaVersion = 3, toolbar = new { commandIds = Enumerable.Repeat("file.open", 65) } }), Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Equal(ToolbarLayout.DefaultIds, result.Settings.Toolbar.CommandIds);
        var before = File.ReadAllBytes(FilePath);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(result.Settings with { Toolbar = new() { CommandIds = ["invalid"] } }, Token));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public void RuntimeResolutionSkipsUnavailableIdsDuplicatesAndRedundantSeparatorsWithoutChangingSettings()
    {
        var ids = new[] { "separator", "edit.resize", "separator", "unknown.future", "separator", "file.open", "file.open", "separator" };
        Assert.Equal(new[] { "edit.resize", "separator", "file.open" }, ToolbarLayout.Resolve(ids, ["edit.resize", "file.open"]));
        Assert.Equal(8, ids.Length);
        Assert.Contains("unknown.future", ids);
        Assert.Empty(ToolbarLayout.Resolve([], ["file.open"]));
        var settings = new PicviumSettings { Metadata = new() { ShowSidebar = true }, Toolbar = new() { CommandIds = ids, ShowLabels = true } };
        var restored = settings with { Toolbar = settings.Toolbar with { CommandIds = ToolbarLayout.DefaultIds, ShowLabels = false } };
        Assert.True(restored.Metadata.ShowSidebar);
        Assert.False(restored.Toolbar.ShowLabels);
        Assert.Equal(ToolbarLayout.DefaultIds, restored.Toolbar.CommandIds);
    }
}
