using Picvium.App.Platform;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

public sealed class UserDataCleanupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-data-cleanup-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private RuntimePaths Paths => RuntimePaths.Resolve(Path.Combine(_folder, "app"), false,
        Path.Combine(_folder, "Roaming"), Path.Combine(_folder, "Local"));
    private static void Write(string path) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "keep exact bytes"); }

    [Fact]
    public void CleanupDeletesOnlyKnownSettingsAndCacheAndKeepsPhotosThemesOtherProfilesAndBackups()
    {
        var paths = Paths; var settings = paths.SettingsDirectory;
        string[] owned = [Path.Combine(settings, "settings.ini"), Path.Combine(settings, "settings.ini.bak"),
            Path.Combine(settings, "settings.v9.bak.ini"), Path.Combine(settings, "settings.v8.bak-" + new string('a', 32) + ".ini"),
            Path.Combine(settings, "settings.corrupt-20261017T0123451234567-" + new string('b', 32) + ".ini"),
            Path.Combine(paths.CacheDirectory, "icons", "v1-30-s-" + new string('a', 64) + ".png")];
        string[] kept = [Path.Combine(settings,"photo.jpg"), Path.Combine(settings,"edited.png"),
            Path.Combine(settings,"themes","my.theme"), Path.Combine(settings,"presets","user.preset"),
            Path.Combine(settings,"settings.ini.user-backup"), Path.Combine(paths.CacheDirectory,"icons","holiday.png"),
            Path.Combine(paths.TemporaryDirectory!,"updates","backup","Picvium.exe"),
            Path.Combine(_folder,"another account","PICVIUM","settings.ini"), Path.Combine(_folder,"outside.jpg")];
        foreach (var file in owned.Concat(kept)) Write(file);
        Assert.Equal(owned.Length, UserDataCleanup.RemoveKnownFiles(paths));
        foreach (var file in owned) Assert.False(File.Exists(file));
        foreach (var file in kept) Assert.Equal("keep exact bytes", File.ReadAllText(file));
    }

    [Fact]
    public void PortableWriteLockPreventsCleanupBeforeAnyFileIsDeleted()
    {
        var paths = Paths; var file = Path.Combine(paths.SettingsDirectory, "settings.ini"); Write(file);
        using var ready = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var holder = new Thread(() => { using var busy = SettingsWriteLock.Acquire(file); ready.Set(); release.Wait(); });
        holder.Start();
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.ThrowsAny<IOException>(() => UserDataCleanup.RemoveKnownFiles(paths));
        }
        finally { release.Set(); holder.Join(); }
        Assert.Equal("keep exact bytes", File.ReadAllText(file));
        Assert.Equal(new[] { file }, Directory.GetFiles(paths.SettingsDirectory));
    }

    [Fact]
    public void UnregisteredProcessCannotRequestUninstallerCleanup()
    { Assert.Equal(2, UserDataCleanup.Execute()); Assert.False(Directory.Exists(Paths.SettingsDirectory)); }
}
