using Picvium.App.Platform;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

public sealed class RuntimePathsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-shared-paths-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private RuntimePaths Paths(string app, bool installed) => RuntimePaths.Resolve(Path.Combine(_folder, app), installed,
        Path.Combine(_folder, "Roaming"), Path.Combine(_folder, "Local"));

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void BothDistributionsShareProfilePathsAndFlagOnlyChangesDistributionKind(bool installed, bool flag)
    {
        var app = Path.Combine(_folder, "app");
        if (flag) { Directory.CreateDirectory(app); File.WriteAllText(Path.Combine(app, "portable.flag"), ""); }
        var paths = Paths("app", installed);
        Assert.Equal(!installed || flag, paths.IsPortable);
        Assert.Equal(Path.Combine(_folder, "Roaming", "PICVIUM"), paths.SettingsDirectory);
        Assert.Equal(Path.Combine(_folder, "Local", "PICVIUM", "cache"), paths.CacheDirectory);
        Assert.Equal(Path.Combine(_folder, "Local", "PICVIUM", "logs"), paths.LogsDirectory);
        Assert.Equal(Path.Combine(_folder, "Local", "PICVIUM", "tmp"), paths.TemporaryDirectory);
        Assert.False(Directory.Exists(Path.Combine(_folder, "Roaming")));
        Assert.False(Directory.Exists(Path.Combine(_folder, "Local")));
    }

    [Fact]
    public async Task SwitchingDistributionsSharesSettingsAndConflictingSavesCannotOverwriteTheWinner()
    {
        var token=TestContext.Current.CancellationToken;
        using var installed=new SettingsStore(Paths("installed",true));
        var initial=await installed.LoadAsync(token);
        await installed.SaveAsync(initial.Settings with { Export=new(){JpegQuality=41} },token);
        using var portable=new SettingsStore(Paths("portable",false));
        var loaded=await portable.LoadAsync(token); Assert.Equal(41,loaded.Settings.Export.JpegQuality);
        await portable.SaveAsync(loaded.Settings with { Export=new(){JpegQuality=72} },token);
        await Assert.ThrowsAsync<IOException>(()=>installed.SaveAsync(initial.Settings,token));
        Assert.Equal(72,(await installed.LoadAsync(token)).Settings.Export.JpegQuality);
        Assert.False(Directory.Exists(Path.Combine(_folder,"installed")));
        Assert.False(Directory.Exists(Path.Combine(_folder,"portable")));
    }

    [Fact]
    public async Task ExeAdjacentAndOldDataSettingsAreNeitherReadMigratedNorModified()
    {
        var token=TestContext.Current.CancellationToken;
        var app=Directory.CreateDirectory(Path.Combine(_folder,"app")).FullName;
        File.WriteAllText(Path.Combine(app,"settings.ini"),"development data must stay exactly");
        Directory.CreateDirectory(Path.Combine(app,"data"));
        File.WriteAllText(Path.Combine(app,"data","settings.json"),"old development data");
        using var store=new SettingsStore(Paths("app",false));
        var loaded=await store.LoadAsync(token); Assert.Equal(SettingsLoadState.Missing,loaded.State);
        await store.SaveAsync(loaded.Settings,token);
        Assert.Equal("development data must stay exactly",File.ReadAllText(Path.Combine(app,"settings.ini")));
        Assert.Equal("old development data",File.ReadAllText(Path.Combine(app,"data","settings.json")));
        Assert.Equal(new[] { "settings.ini" }, Directory.GetFiles(app).Select(Path.GetFileName));
    }

    [Fact]
    public Task ViewerUsesSharedSettingsThroughTheExistingLoadAndSaveFlow()=>ViewerUi.Run(async()=>
    {
        var paths=Paths("installed",true);
        using(var store=new SettingsStore(paths)){
            var loaded=await store.LoadAsync(TestContext.Current.CancellationToken);
            await store.SaveAsync(loaded.Settings with {Viewer=new(){Smooth=true},Export=new(){JpegQuality=43}},TestContext.Current.CancellationToken);
        }
        var window=ViewerUi.Show();
        try{
            await window.InitializePreferencesAsync(Paths("portable",false));
            Assert.True(ViewerUi.Field<PicviumSettings>(window,"_preferences").Viewer.Smooth);
            await window.Actions.ExecuteAsync("view.smooth");
            window.Close(); await ViewerUi.Until(()=>!window.IsVisible);
            using var reopened=new SettingsStore(paths);
            var saved=await reopened.LoadAsync(TestContext.Current.CancellationToken);
            Assert.False(saved.Settings.Viewer.Smooth); Assert.Equal(43,saved.Settings.Export.JpegQuality);
        }finally{window.Close();}
        return 0;
    });
}
