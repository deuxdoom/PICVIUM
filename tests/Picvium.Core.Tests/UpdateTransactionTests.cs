using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Picvium.Core.Updates;

namespace Picvium.Core.Tests;

public sealed class UpdateTransactionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-update-install-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_root, true);
    private string At(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
    private static void WriteFiles(string root, Dictionary<string, byte[]> files, string version)
    {
        foreach (var file in files)
        {
            var path = UpdatePackage.Inside(root, file.Key); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, file.Value);
        }
        File.WriteAllText(UpdatePackage.Inside(root, UpdatePackage.ManifestPath), JsonSerializer.Serialize(UpdateTests.Manifest(files, version), UpdatePackage.JsonOptions));
    }

    private UpdatePlan Prepare()
    {
        var old = UpdateTests.PackageFiles(); old["lib/removed.dll"] = [9, 8, 7]; old["lang/Korean.lang"] = [10];
        old["themes/default/theme.json"] = [11]; old["themes/default/file.open.svg"] = [12];
        WriteFiles(_root, old, "1.0.2");
        File.WriteAllText(At("settings.ini"), "my exe-adjacent settings");
        File.WriteAllText(At("settings.ini.bak"), "my settings backup");
        File.WriteAllText(At("settings.v8.bak.ini"), "my migration backup");
        Directory.CreateDirectory(At("data")); File.WriteAllText(At("data/settings.ini"), "my settings");
        Directory.CreateDirectory(At("themes/custom")); File.WriteAllText(At("themes/custom/theme.json"), "my theme");
        File.WriteAllText(At("themes/custom.theme"), "my single-file theme");
        File.WriteAllText(At("portable.flag"), ""); File.WriteAllText(At("photo.jpg"), "my original image");
        var workspace = Directory.CreateDirectory(At(".picvium-update/" + Guid.NewGuid().ToString("N"))).FullName;
        var files = UpdateTests.PackageFiles(); files["lib/added.dll"] = [6, 6, 6];
        files["themes/default.theme"] = [13, 14, 15];
        var package = Path.Combine(workspace, "package.zip");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            foreach (var file in files) { using var output = zip.CreateEntry(file.Key).Open(); output.Write(file.Value); }
            using var manifest = zip.CreateEntry(UpdatePackage.ManifestPath).Open();
            JsonSerializer.Serialize(manifest, UpdateTests.Manifest(files), UpdatePackage.JsonOptions);
        }
        var release = UpdateRelease.Parse(UpdateTests.ReleaseJson(File.ReadAllBytes(package)), new(1, 0, 2))!;
        var plan = new UpdatePlan(_root, workspace, "1.0.2", release, Environment.ProcessId, DateTime.UtcNow.Ticks, Guid.NewGuid().ToString("N"));
        plan.Save();
        UpdatePackage.Extract(package, plan.Staged, release, Token);
        File.WriteAllText(plan.ConsentFile, plan.Nonce);
        return plan;
    }

    private void AssertUserFilesPreserved()
    {
        Assert.Equal("my exe-adjacent settings", File.ReadAllText(At("settings.ini")));
        Assert.Equal("my settings backup", File.ReadAllText(At("settings.ini.bak")));
        Assert.Equal("my migration backup", File.ReadAllText(At("settings.v8.bak.ini")));
        Assert.Equal("my settings", File.ReadAllText(At("data/settings.ini")));
        Assert.Equal("my theme", File.ReadAllText(At("themes/custom/theme.json")));
        Assert.Equal("my single-file theme", File.ReadAllText(At("themes/custom.theme")));
        Assert.Equal("my original image", File.ReadAllText(At("photo.jpg")));
        Assert.True(File.Exists(At("portable.flag")));
    }
    private void AssertOldRestored(UpdatePlan plan)
    {
        Assert.Equal(new byte[] { 10 }, File.ReadAllBytes(At("lang/Korean.lang")));
        Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(At("lib/removed.dll")));
        Assert.False(File.Exists(At("lib/added.dll")));
        Assert.Equal(new byte[] { 11 }, File.ReadAllBytes(At("themes/default/theme.json")));
        Assert.Equal(new byte[] { 12 }, File.ReadAllBytes(At("themes/default/file.open.svg")));
        Assert.False(File.Exists(At("themes/default.theme")));
        Assert.Equal("rolledBack", UpdateTransaction.ReadJournal(plan).State);
        AssertUserFilesPreserved();
    }

    [Fact]
    public async Task FullPackageUpdatesRemovesStaleFilesAndPreservesUserData()
    {
        var plan = Prepare(); var started = false;
        Assert.Equal(plan, UpdatePlan.Read(plan.PlanFile));
        await UpdateTransaction.ApplyAsync(plan, () => { started = true; Assert.False(File.Exists(At("lib/removed.dll"))); return Task.CompletedTask; });
        Assert.True(started);
        Assert.Equal("complete", UpdateTransaction.ReadJournal(plan).State);
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(At("lang/Korean.lang")));
        Assert.True(File.Exists(At("lib/added.dll")));
        Assert.Equal(new byte[] { 13, 14, 15 }, File.ReadAllBytes(At("themes/default.theme")));
        Assert.False(File.Exists(At("themes/default/theme.json")));
        Assert.False(File.Exists(At("themes/default/file.open.svg")));
        AssertUserFilesPreserved();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public async Task FailureDuringReplacementRestoresEveryPreviousByte(int failAfter)
    {
        var plan = Prepare(); var installed = 0; var started = false;
        await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () => { started = true; return Task.CompletedTask; },
            (_, _) => { if (++installed == failAfter) throw new IOException("injected disk error"); }));
        Assert.False(started); AssertOldRestored(plan);
        UpdateTransaction.Recover(plan); AssertOldRestored(plan); // Repeat recovery is safe.
    }

    [Fact]
    public async Task NewAppStartFailureRestoresPreviousPackage()
    {
        var plan = Prepare();
        await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () => throw new IOException("startup timeout")));
        AssertOldRestored(plan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyLanguageFilesAreReplacedOrRestoredWithoutTouchingSettings(bool failStartup)
    {
        var plan = Prepare();
        var oldManifest = JsonSerializer.Deserialize<PackageManifest>(File.ReadAllText(At(UpdatePackage.ManifestPath)), UpdatePackage.JsonOptions)!;
        var oldFiles = oldManifest.Files.ToDictionary(f => f.Path, f => File.ReadAllBytes(At(f.Path)));
        foreach (var (current, legacy) in new[] { ("lang/Korean.lang", "lang/ko.json"), ("lang/English.lang", "lang/en.json") })
        {
            oldFiles[legacy] = oldFiles[current];
            oldFiles.Remove(current);
            File.Delete(At(current));
        }
        WriteFiles(_root, oldFiles, "1.0.2");
        using (var manifest = File.OpenRead(At(UpdatePackage.ManifestPath)))
            Assert.Throws<InvalidDataException>(() => UpdatePackage.ReadManifest(manifest, new(1, 0, 2)));
        if (failStartup)
        {
            await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () => throw new IOException("startup timeout")));
            Assert.Equal(new byte[] { 10 }, File.ReadAllBytes(At("lang/ko.json")));
            Assert.False(File.Exists(At("lang/Korean.lang")));
            Assert.False(File.Exists(At("lang/English.lang")));
        }
        else
        {
            await UpdateTransaction.ApplyAsync(plan, () => Task.CompletedTask);
            Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(At("lang/Korean.lang")));
            Assert.True(File.Exists(At("lang/English.lang")));
            Assert.False(File.Exists(At("lang/ko.json")));
            Assert.False(File.Exists(At("lang/en.json")));
        }
        AssertUserFilesPreserved();
    }

    [Fact]
    public async Task MissingExitConsentCannotChangeInstalledFiles()
    {
        var plan = Prepare(); File.Delete(plan.ConsentFile);
        await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () => Task.CompletedTask));
        Assert.False(File.Exists(plan.JournalFile));
        Assert.Equal(new byte[] { 10 }, File.ReadAllBytes(At("lang/Korean.lang")));
    }

    [Fact]
    public void OversizedPlanIsRejectedBeforeCreatingAHelperPlanFile()
    {
        var plan = Prepare(); File.Delete(plan.PlanFile);
        var oversized = plan with { Release = plan.Release with { Notes = new string('x', 70000) } };
        Assert.Throws<InvalidDataException>(oversized.Save);
        Assert.False(File.Exists(plan.PlanFile));
    }

    [Fact]
    public async Task UnownedCollisionIsPreservedAndInstallDoesNotStart()
    {
        var plan = Prepare(); File.WriteAllText(At("lib/added.dll"), "my unrelated file");
        await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () => Task.CompletedTask));
        Assert.Equal("my unrelated file", File.ReadAllText(At("lib/added.dll")));
        Assert.False(File.Exists(plan.JournalFile)); AssertUserFilesPreserved();
    }

    [Fact]
    public async Task MutatedStagedManifestAndFileCannotOverrideSignedZip()
    {
        var plan = Prepare();
        var staged = UpdateTests.PackageFiles(); staged["lib/added.dll"] = [99];
        WriteFiles(plan.Staged, staged, "1.0.3");
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateTransaction.ApplyAsync(plan, () => Task.CompletedTask));
        Assert.False(File.Exists(plan.JournalFile));
        Assert.Equal(new byte[] { 10 }, File.ReadAllBytes(At("lang/Korean.lang")));
    }

    [Fact]
    public async Task LockedOldFileRollsBackPartialInstall()
    {
        var plan = Prepare();
        // FileShare.None is a real Windows sharing violation, after earlier files have changed.
        if (!OperatingSystem.IsWindows()) return;
        using (var locked = new FileStream(At("lib/removed.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () => Task.CompletedTask));
        // Pre-install verification encountered the lock before creating a journal.
        Assert.False(File.Exists(plan.JournalFile));
        Assert.Equal(new byte[] { 10 }, File.ReadAllBytes(At("lang/Korean.lang")));
        AssertUserFilesPreserved();
    }

    [Fact]
    public async Task AFileLockedAfterPreflightRollsBackAlreadyInstalledFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        var plan = Prepare(); FileStream? locked = null;
        try
        {
            await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () => Task.CompletedTask, (_, _) =>
            {
                // Permit reads for hash-based recovery, but deny delete/rename on an upcoming old file.
                locked ??= new FileStream(At("lib/removed.dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
            }));
        }
        finally { locked?.Dispose(); }
        AssertOldRestored(plan);
    }

    [Fact]
    public async Task RecoveryDoesNotDeleteUnrelatedBytesAndCanResumeAfterConflictIsRemoved()
    {
        var plan = Prepare();
        await Assert.ThrowsAsync<IOException>(() => UpdateTransaction.ApplyAsync(plan, () =>
        {
            File.WriteAllText(At("lib/added.dll"), "concurrent user file");
            throw new IOException("startup failed");
        }));
        Assert.Equal("concurrent user file", File.ReadAllText(At("lib/added.dll")));
        Assert.True(Directory.Exists(plan.Backup));
        // Restore the package byte to emulate the conflict being resolved, then re-run recovery.
        File.WriteAllBytes(At("lib/added.dll"), [6, 6, 6]);
        UpdateTransaction.Recover(plan); AssertOldRestored(plan);
    }
}
