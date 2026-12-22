using System.Text.Json;
using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-settings-").FullName;
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => true;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }
    private SettingsStore Store() => new(new Paths(_folder));
    private string FilePath => Path.Combine(_folder, "settings.ini");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task V1MetadataMigrationPreservesExistingAndUnknownPreferencesWithoutSidecars()
    {
        const string original = """
            {"schemaVersion":1,"appearance":{"showToolbar":false},"viewer":{"smooth":true},"export":{"jpegQuality":72},"metadata":{"futurePrivateFlag":"preserve"},"unknown":true}
            """;
        await File.WriteAllTextAsync(FilePath, original, Token);
        using var store = Store();
        var result = await store.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Migrated, result.State);
        Assert.Equal(PicviumSettings.CurrentVersion, result.Settings.SchemaVersion);
        Assert.False(result.Settings.Metadata.ShowSidebar);
        Assert.True(result.Settings.Viewer.Smooth);
        Assert.False(result.Settings.Appearance.ShowToolbar);
        Assert.Equal(72, result.Settings.Export.JpegQuality);
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        await store.SaveAsync(result.Settings with { Metadata = result.Settings.Metadata with { ShowSidebar = true } }, Token);
        using var reloaded = Store();
        var current = await reloaded.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Loaded, current.State);
        Assert.True(current.Settings.Metadata.ShowSidebar);
        Assert.Equal("preserve", current.Settings.Metadata.Extra!["futurePrivateFlag"].GetString());
        Assert.True(current.Settings.Extra!["unknown"].GetBoolean());
    }

    [Fact]
    public async Task InvalidMetadataBooleanUsesOnlyItsDefault()
    {
        await File.WriteAllTextAsync(FilePath, "{\"schemaVersion\":2,\"viewer\":{\"smooth\":true},\"metadata\":{\"showSidebar\":\"wrong\"}}", Token);
        using var store = Store();
        var result = await store.LoadAsync(Token);
        Assert.False(result.Settings.Metadata.ShowSidebar);
        Assert.True(result.Settings.Viewer.Smooth);
        Assert.Contains(result.Issues, i => i.Key == "metadata.showSidebar");
    }

    [Fact]
    public async Task MigrationIsSavedOnceWithoutAPreferenceChangeOrSidecars()
    {
        const string original = """
            {"schemaVersion":6,"viewer":{"smooth":true,"futureOption":"preserve"},"export":{"jpegQuality":78},"futureCategory":{"enabled":true}}
            """;
        await File.WriteAllTextAsync(FilePath, original, Token);
        using (var first = Store())
        {
            var migrated = await first.LoadAsync(Token);
            Assert.Equal(SettingsLoadState.Migrated, migrated.State);
            Assert.True(migrated.CanSave);
            Assert.DoesNotContain(migrated.Issues, issue => issue.Key == "migrationSave");
        }
        using (var json = JsonDocument.Parse(await File.ReadAllTextAsync(FilePath, Token)))
        {
            Assert.Equal(PicviumSettings.CurrentVersion, json.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("preserve", json.RootElement.GetProperty("viewer").GetProperty("futureOption").GetString());
            Assert.True(json.RootElement.GetProperty("futureCategory").GetProperty("enabled").GetBoolean());
        }
        var persisted = await File.ReadAllBytesAsync(FilePath, Token);
        for (var i = 0; i < 3; i++)
        {
            using var reload = Store();
            var result = await reload.LoadAsync(Token);
            Assert.Equal(SettingsLoadState.Loaded, result.State);
            Assert.True(result.Settings.Viewer.Smooth);
            Assert.Equal(78, result.Settings.Export.JpegQuality);
            Assert.Equal(persisted, await File.ReadAllBytesAsync(FilePath, Token));
        }
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task FailedMigrationCommitKeepsValidPreferencesAndTheExactOriginalForRetry()
    {
        if (!OperatingSystem.IsWindows()) return; // deny-replace sharing semantics are Windows-specific
        const string original = "{\"schemaVersion\":6,\"viewer\":{\"smooth\":true},\"export\":{\"jpegQuality\":71}}";
        await File.WriteAllTextAsync(FilePath, original, Token);
        using (var denyReplace = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var store = Store())
        {
            var result = await store.LoadAsync(Token);
            Assert.Equal(SettingsLoadState.Migrated, result.State);
            Assert.True(result.Settings.Viewer.Smooth);
            Assert.Equal(71, result.Settings.Export.JpegQuality);
            Assert.Contains(result.Issues, issue => issue.Key == "migrationSave");
            Assert.Equal(original, await File.ReadAllTextAsync(FilePath, Token));
            Assert.Empty(Directory.GetFiles(_folder, "settings.corrupt-*.ini"));
            Assert.Empty(Directory.GetFiles(_folder, "*.tmp-*"));
        }
        using var retry = Store();
        var retried = await retry.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Migrated, retried.State);
        Assert.Empty(retried.Issues);
        Assert.True(retried.Settings.Viewer.Smooth);
        using var after = Store();
        Assert.Equal(SettingsLoadState.Loaded, (await after.LoadAsync(Token)).State);
    }

    [Fact]
    public async Task RepeatedSavesLeaveOnlySettingsAndPreservePreexistingSidecars()
    {
        using var store = Store();
        Assert.Equal(SettingsLoadState.Missing, (await store.LoadAsync(Token)).State);
        var first = new PicviumSettings { Viewer = new() { Smooth = true }, Appearance = new() { ShowToolbar = false }, Export = new() { AvifQuality = 73 } };
        await store.SaveAsync(first, Token);
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        string[] existing = [FilePath + ".bak", FilePath + ".lock", Path.Combine(_folder, "settings.v9.bak.ini")];
        foreach (var file in existing) await File.WriteAllTextAsync(file, "existing user data", Token);
        for (var i = 0; i < 3; i++) await store.SaveAsync(first with { Viewer = new() { Smooth = false } }, Token);
        foreach (var file in existing) Assert.Equal("existing user data", await File.ReadAllTextAsync(file, Token));
        Assert.Equal(4, Directory.GetFiles(_folder).Length);
        using var other = Store();
        var result = await other.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Loaded, result.State);
        Assert.False(result.Settings.Viewer.Smooth);
        Assert.False(result.Settings.Appearance.ShowToolbar);
        Assert.Equal(73, result.Settings.Export.AvifQuality);
        Assert.NotNull(result.Settings.LastSavedUtc);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp-*"));
    }

    [Fact]
    public async Task InvalidKnownKeysDefaultIndividuallyAndUnknownNestedValuesRoundTrip()
    {
        await File.WriteAllTextAsync(FilePath, """
            { "schemaVersion": 1, "viewer": { "smooth": true, "futureOption": { "color": "白" } },
              "appearance": { "showToolbar": "wrong", "showStatusBar": false },
              "export": { "jpegQuality": 0, "webpQuality": 67, "avifQuality": "bad" }, "futureCategory": [1,2,3] }
            """, Token);
        using var store = Store();
        var result = await store.LoadAsync(Token);
        Assert.True(result.Settings.Viewer.Smooth);
        Assert.True(result.Settings.Appearance.ShowToolbar);
        Assert.False(result.Settings.Appearance.ShowStatusBar);
        Assert.Equal(90, result.Settings.Export.JpegQuality);
        Assert.Equal(67, result.Settings.Export.WebpQuality);
        Assert.Equal(80, result.Settings.Export.AvifQuality);
        Assert.Contains(result.Issues, issue => issue.Key == "appearance.showToolbar");
        await store.SaveAsync(result.Settings, Token);
        using var json = JsonDocument.Parse(File.ReadAllBytes(FilePath));
        Assert.Equal("白", json.RootElement.GetProperty("viewer").GetProperty("futureOption").GetProperty("color").GetString());
        Assert.Equal(3, json.RootElement.GetProperty("futureCategory").GetArrayLength());
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":true}")]
    [InlineData("{\"schemaVersion\":1,\"viewer\":{\"smooth\":true,\"smooth\":false}}")]
    public async Task CorruptionAndPreexistingBackupArePreservedWithoutCreatingSidecars(string corruption)
    {
        using var store = Store();
        await store.LoadAsync(Token);
        await store.SaveAsync(new() { Viewer = new() { Smooth = true } }, Token);
        File.Copy(FilePath, FilePath + ".bak"); // Existing backup from an older build, never generated by the store.
        await store.SaveAsync(new() { Viewer = new() { Smooth = false } }, Token);
        await File.WriteAllTextAsync(FilePath, corruption, Token);
        using var reload = Store();
        var result = await reload.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.RecoveredBackup, result.State);
        Assert.True(result.Settings.Viewer.Smooth);
        Assert.False(result.CanSave);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reload.SaveAsync(result.Settings, Token));
        Assert.Equal(corruption, await File.ReadAllTextAsync(FilePath, Token));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public async Task UnversionedPrototypeMigratesWithoutSidecarsAndFutureVersionIsUntouched()
    {
        const string prototype = "{\"viewer\":{\"smooth\":true}}";
        await File.WriteAllTextAsync(FilePath, prototype, Token);
        using (var store = Store())
        {
            var result = await store.LoadAsync(Token);
            Assert.Equal(SettingsLoadState.Migrated, result.State);
            Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
            Assert.True(result.Settings.Viewer.Smooth);
            await store.SaveAsync(result.Settings, Token);
        }
        const string future = "{\"schemaVersion\":99,\"viewer\":{\"newMode\":\"unrecognized\"}}";
        await File.WriteAllTextAsync(FilePath, future, Token);
        using var newer = Store();
        var newerResult = await newer.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.FutureVersion, newerResult.State);
        Assert.False(newerResult.CanSave);
        await Assert.ThrowsAsync<InvalidOperationException>(() => newer.SaveAsync(new(), Token));
        Assert.Equal(future, await File.ReadAllTextAsync(FilePath, Token));
    }

    [Fact]
    public async Task ExternalEditAndCompetingWriterCannotBeOverwritten()
    {
        using var first = Store();
        await first.LoadAsync(Token);
        await first.SaveAsync(new(), Token);
        using var other = Store();
        await other.LoadAsync(Token);
        await first.SaveAsync(new() { Viewer = new() { Smooth = true } }, Token);
        var actual = File.ReadAllBytes(FilePath);
        await Assert.ThrowsAsync<IOException>(() => other.SaveAsync(new(), Token));
        Assert.Equal(actual, File.ReadAllBytes(FilePath));
        await first.LoadAsync(Token);
        // A dedicated thread owns the mutex throughout the async writer; ownership is thread-affine.
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() => { using var busy = SettingsWriteLock.Acquire(FilePath); ready.Set(); release.Wait(); });
        holder.Start();
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(5), Token));
            await Assert.ThrowsAsync<IOException>(() => first.SaveAsync(new(), Token));
        }
        finally { release.Set(); holder.Join(); }
        Assert.Equal(actual, File.ReadAllBytes(FilePath));
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task CancellationAndFailedCommitPreserveTheFileAndRemoveTemporaryWrites()
    {
        using var store = Store();
        await store.LoadAsync(Token);
        await store.SaveAsync(new(), Token);
        var original = File.ReadAllBytes(FilePath);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(new(), cancel.Token));
        if (OperatingSystem.IsWindows())
        {
            // Readers can read but this handle denies delete/replace, forcing failure at the atomic commit.
            using var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(new() { Viewer = new() { Smooth = true } }, Token));
        }
        Assert.Equal(original, File.ReadAllBytes(FilePath));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp-*"));
    }

    [Fact]
    public async Task OversizedInputIsReadOnlyAndNeverTruncated()
    {
        var bytes = new byte[(1 << 20) + 1];
        await File.WriteAllBytesAsync(FilePath, bytes, Token);
        using var store = Store();
        var result = await store.LoadAsync(Token);
        Assert.False(result.CanSave);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new(), Token));
        Assert.Equal(bytes, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public async Task CorruptionWithoutBackupUsesDefaultsAndKeepsOriginalBytes()
    {
        const string text = "{unfinished";
        await File.WriteAllTextAsync(FilePath, text, Token);
        using var store = Store();
        var result = await store.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Unavailable, result.State);
        Assert.False(result.CanSave);
        Assert.False(result.Settings.Viewer.Smooth);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new(), Token));
        Assert.Equal(text, await File.ReadAllTextAsync(FilePath, Token));
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
    }
}
