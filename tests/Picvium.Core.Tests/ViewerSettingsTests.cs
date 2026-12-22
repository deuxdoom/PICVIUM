using Picvium.Core.Settings;

namespace Picvium.Core.Tests;

public sealed class ViewerSettingsTests
{
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => true;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }
    [Fact]
    public async Task V10MigratesWithoutChangingDefaultsAndNewValuesRoundTripWithUnknownFields()
    {
        var directory = Directory.CreateTempSubdirectory("picvium-view-settings-").FullName;
        try
        {
            var path = Path.Combine(directory, "settings.ini");
            await File.WriteAllTextAsync(path, """{"schemaVersion":10,"viewer":{"smooth":true,"futureValue":"keep"},"history":{"futureHistory":7}}""", TestContext.Current.CancellationToken);
            using var store = new SettingsStore(new Paths(directory));
            var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(SettingsLoadState.Migrated, loaded.State); Assert.Equal(PicviumSettings.CurrentVersion, loaded.Settings.SchemaVersion);
            Assert.True(loaded.Settings.Viewer.Smooth); Assert.False(loaded.Settings.Viewer.Wrap); Assert.Equal(0, loaded.Settings.Viewer.RawMode);
            var settings = loaded.Settings with { Viewer = loaded.Settings.Viewer with { Sort = 3, Descending = true, Wrap = true, Background = 1,
                Dark = true, OpeningZoom = 4, EnlargeSmall = true, Wheel = 2, RawMode = 1, MonitorColor = true, HideRawJpeg = true,
                SlideSeconds = 17, SlideRandom = true, SlideRepeat = true, SlideFullScreen = false },
                History = loaded.Settings.History with { Files = [Path.Combine(directory, "image.png")], Destinations = [directory] } };
            await store.SaveAsync(settings, TestContext.Current.CancellationToken);
            var result = await store.LoadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(settings.Viewer.Sort, result.Settings.Viewer.Sort); Assert.True(result.Settings.Viewer.Descending);
            Assert.True(result.Settings.Viewer.Wrap); Assert.True(result.Settings.Viewer.Dark); Assert.Equal(4, result.Settings.Viewer.OpeningZoom);
            Assert.Equal(17, result.Settings.Viewer.SlideSeconds); Assert.True(result.Settings.Viewer.MonitorColor);
            Assert.Equal("keep", result.Settings.Viewer.Extra!["futureValue"].GetString());
            Assert.Equal(7, result.Settings.History.Extra!["futureHistory"].GetInt32()); Assert.Equal(settings.History.Files, result.Settings.History.Files);
            Assert.Equal(new[] { path }, Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, true); }
    }
}
