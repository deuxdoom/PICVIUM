using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Picvium.App.Platform;
using Picvium.Core.Updates;

namespace Picvium.App.Tests;

public sealed class InstallerCleanupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-installer-cleanup-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Root => Path.Combine(_folder, "installed");
    private string Previous => Path.Combine(_folder, "previous.json");
    private string Hash => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Previous)));
    private static PackageFile Entry(string path, byte[] data) => new(path, data.Length, Convert.ToHexString(SHA256.HashData(data)));
    private Dictionary<string, byte[]> Files()
    {
        var pe = new byte[256]; pe[0] = 0x4D; pe[1] = 0x5A; pe[0x3C] = 64; pe[64] = 0x50; pe[65] = 0x45; pe[68] = 0x64; pe[69] = 0x86;
        return new() { ["Picvium.exe"] = pe, ["lib/libSkiaSharp.dll"] = [1], ["lang/Korean.lang"] = [2], ["lang/English.lang"] = [3],
            ["lib/dotnet/host/fxr/10.0.13/hostfxr.dll"] = [4], ["lib/dotnet/shared/Microsoft.NETCore.App/10.0.13/coreclr.dll"] = [5] };
    }
    private void Write(string relative, byte[] data)
    {
        var path = UpdatePackage.Inside(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, data);
    }
    private void Prepare(params (string Path, byte[] Data)[] removed)
    {
        var files = Files();
        foreach (var file in files) Write(file.Key, file.Value);
        File.WriteAllText(UpdatePackage.Inside(Root, UpdatePackage.ManifestPath), JsonSerializer.Serialize(
            new PackageManifest(1, "1.0.2", files.Select(f => Entry(f.Key, f.Value)).ToArray()), UpdatePackage.JsonOptions));
        foreach (var file in removed) Write(file.Path, file.Data);
        File.WriteAllText(Previous, JsonSerializer.Serialize(new PackageManifest(1, "1.0.1",
            files.Select(f => Entry(f.Key, f.Value)).Concat(removed.Select(f => Entry(f.Path, f.Data))).ToArray()), UpdatePackage.JsonOptions));
    }

    [Fact]
    public void OnlyUnchangedObsoleteOwnedFilesAreRemovedAndProtectedFilesStay()
    {
        Prepare(("lib/obsolete.dll", [10]), ("lib/modified.dll", [11]), ("lib/photo.jpg", [12]),
            ("lib/presets/default.preset", [13]), ("lib/settings.ini", [14]));
        Write("lib/modified.dll", [99]); Write("lib/unlisted.dll", [15]);
        var custom = Path.Combine(Root, "themes", "custom.theme"); Directory.CreateDirectory(Path.GetDirectoryName(custom)!); File.WriteAllText(custom, "user theme");
        var settings = Path.Combine(Root, "settings.ini"); File.WriteAllText(settings, "user settings");
        var kept = WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), Hash);
        Assert.False(File.Exists(Path.Combine(Root, "lib/obsolete.dll")));
        Assert.Equal([99], File.ReadAllBytes(Path.Combine(Root, "lib/modified.dll")));
        Assert.Equal([15], File.ReadAllBytes(Path.Combine(Root, "lib/unlisted.dll")));
        Assert.Equal("user theme", File.ReadAllText(custom)); Assert.Equal("user settings", File.ReadAllText(settings));
        Assert.Equal(4, kept.Length);
        foreach (var path in new[] { "lib/modified.dll", "lib/photo.jpg", "lib/presets/default.preset", "lib/settings.ini" }) Assert.Contains(path, kept);
    }

    [Fact]
    public void LockedObsoleteFilesArePreserved()
    {
        Prepare(("lib/locked.dll", [7]));
        using var locked = File.Open(Path.Combine(Root, "lib/locked.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Contains("lib/locked.dll", WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), Hash));
        Assert.True(File.Exists(Path.Combine(Root, "lib/locked.dll")));
    }

    [Theory]
    [InlineData("../outside.dll")]
    [InlineData("settings.ini")]
    [InlineData("themes/custom.theme")]
    public void UnownedOrEscapingPreviousEntriesRefuseAllCleanup(string path)
    {
        Prepare(("lib/obsolete.dll", [10]));
        var manifest = JsonSerializer.Deserialize<PackageManifest>(File.ReadAllText(Previous), UpdatePackage.JsonOptions)!;
        File.WriteAllText(Previous, JsonSerializer.Serialize(manifest with { Files = manifest.Files.Append(Entry(path, [1])).ToArray() }, UpdatePackage.JsonOptions));
        Assert.Throws<InvalidDataException>(() => WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), Hash));
        Assert.True(File.Exists(Path.Combine(Root, "lib/obsolete.dll")));
    }

    [Fact]
    public void IncompleteOrTamperedNewPackageCannotDeletePreviousFiles()
    {
        Prepare(("lib/obsolete.dll", [10])); Write("lib/libSkiaSharp.dll", [9]);
        Assert.Throws<InvalidDataException>(() => WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), Hash));
        Assert.True(File.Exists(Path.Combine(Root, "lib/obsolete.dll")));
    }

    [Fact]
    public void NewerOrOversizedPreviousManifestCannotDeleteFiles()
    {
        Prepare(("lib/obsolete.dll", [10]));
        File.WriteAllText(Previous, File.ReadAllText(Previous).Replace("1.0.1", "1.0.3"));
        Assert.Throws<InvalidDataException>(() => WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), Hash));
        File.WriteAllText(Previous, new string(' ', 2 * 1024 * 1024 + 1), Encoding.UTF8);
        Assert.Throws<InvalidDataException>(() => WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), Hash));
        Assert.True(File.Exists(Path.Combine(Root, "lib/obsolete.dll")));
    }

    [Fact]
    public void PortableOrTestHostsCannotInvokeInstallerCleanup()
        => Assert.Equal(2, WindowsInstallation.PrunePreviousPackage(Previous, Path.Combine(_folder, "kept.txt"), new string('0', 64)));

    [Fact]
    public void ChangedOwnershipManifestIsNotTrusted()
    {
        Prepare(("lib/obsolete.dll", [10])); var recorded = Hash;
        File.AppendAllText(Previous, " ");
        Assert.Throws<InvalidDataException>(() => WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), recorded));
        Assert.True(File.Exists(Path.Combine(Root, "lib/obsolete.dll")));
    }

    [Fact]
    public void LegacyInstallationWithoutRecordedOwnershipKeepsEveryObsoleteFile()
    {
        Prepare(("lib/obsolete.dll", [10]));
        Assert.Contains("lib/obsolete.dll", WindowsInstallation.PruneObsoleteFiles(Root, Previous, new(1, 0, 2), "-"));
        Assert.Equal([10], File.ReadAllBytes(Path.Combine(Root, "lib/obsolete.dll")));
    }
}
