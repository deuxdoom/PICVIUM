using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Picvium.App.Platform;
using Picvium.Core.Updates;

namespace Picvium.App.Tests;

/// <summary>Opt-in real Inno test. Only a new temp installation is allowed; existing installations are never changed.</summary>
[SupportedOSPlatform("windows")]
public sealed class InstalledUpgradeIntegrationTests
{
    [Fact(Explicit = true)]
    public async Task RealSetupUpgradeHelperConsentFailuresAndUninstallPreserveUserFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        var oldSetup = Environment.GetEnvironmentVariable("PICVIUM_TEST_OLD_SETUP") ?? throw new InvalidOperationException("Set PICVIUM_TEST_OLD_SETUP.");
        var setup = Environment.GetEnvironmentVariable("PICVIUM_TEST_SETUP") ?? throw new InvalidOperationException("Set PICVIUM_TEST_SETUP.");
        var evidence = Environment.GetEnvironmentVariable("PICVIUM_TEST_INSTALL_EVIDENCE") ?? throw new InvalidOperationException("Set PICVIUM_TEST_INSTALL_EVIDENCE.");
        Assert.False(RegistryKeyExists(WindowsInstallation.RegistryPath), "An installation exists; refusing to touch it.");
        var root = Directory.CreateTempSubdirectory("picvium-inno-integration-").FullName;
        var workspace = Path.Combine(UpdatePlan.InstalledWorkspaceParent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var oldPortable = PortableRegistrationSnapshot();
        var phases = new Dictionary<string, object>();
        UpdatePlan? plan = null;
        string? adoptedRoot = null;
        try
        {
            Assert.Equal(0, await RunSetup(oldSetup, root, Path.Combine(evidence, "old-install.log"), noIcons: false));
            var exe = Path.Combine(root, "Picvium.exe");
            Assert.True(WindowsInstallation.IsInstalled(exe));
            WindowsUpdateHost.CheckVersion(exe, new(1, 0, 1));
            Assert.Equal(UpdatePackageKind.Installed, WindowsUpdateHost.PackageKind(root));
            Assert.Equal(UpdatePackageKind.Portable, WindowsUpdateHost.PackageKind(ViewerUi.RepositoryRoot()));
            File.WriteAllText(Path.Combine(root, "settings.ini"), "[General]\nUserFixture=preserve exactly\n");
            Directory.CreateDirectory(Path.Combine(root, "data"));
            Directory.CreateDirectory(Path.Combine(root, "themes", "custom"));
            string[] users = ["settings.ini", "photo.jpg", "data/keep.txt", "themes/custom/keep.theme"];
            foreach (var name in users.Skip(1)) File.WriteAllText(Path.Combine(root, name), "user fixture " + name);
            var saved = users.ToDictionary(n => n, n => Hash(Path.Combine(root, n)));
            var original = Hash(exe);
            var cleanupFixture = File.Exists(Path.Combine(root, "lib/obsolete-owned.dll"));
            var legacyOwnership = Environment.GetEnvironmentVariable("PICVIUM_TEST_LEGACY_MANIFEST") == "1";
            string[] protectedObsolete = ["lib/obsolete-modified.dll", "lib/obsolete-photo.jpg", "lib/presets/keep.preset"];
            if (legacyOwnership)
            {
                using var key = Registry.CurrentUser.OpenSubKey(WindowsInstallation.RegistryPath, writable: true);
                key!.DeleteValue("PicviumManifestSHA256");
                protectedObsolete = [.. protectedObsolete, "lib/obsolete-owned.dll"];
            }
            Dictionary<string, string>? protectedHashes = null;
            phases["oldVersion"] = FileVersionInfo.GetVersionInfo(exe).FileVersion!;
            var shortcutRoot = Environment.GetEnvironmentVariable("PICVIUM_TEST_SHORTCUT_ROOT") ?? throw new InvalidOperationException("Set PICVIUM_TEST_SHORTCUT_ROOT.");
            Assert.True(File.Exists(Path.Combine(shortcutRoot, "start-menu", "Picvium.lnk")));
            Assert.False(File.Exists(Path.Combine(shortcutRoot, "desktop", "Picvium.lnk")));
            phases["shortcuts"] = "real Start-menu link in redirected test root; desktop initially off";
            var bytes = new FileInfo(setup).Length;
            var release = new UpdateRelease(new(1, 0, 2), "1.0.2", "", new("PICVIUM_v102_Setup.exe",
                new("https://github.com/deuxdoom/PICVIUM/releases/download/1.0.2/PICVIUM_v102_Setup.exe"), bytes, Hash(setup)), null)
                { PackageKind = UpdatePackageKind.Installed };
            // A controlled parent exits normally without consent. The real copied helper must refuse to run Setup.
            var parentStart = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true };
            foreach (var a in new[] { "-NoProfile", "-Command", "$null=[Console]::ReadLine()" }) parentStart.ArgumentList.Add(a);
            using var parent = Process.Start(parentStart)!;
            plan = new(root, workspace, "1.0.1", release, parent.Id, parent.StartTime.ToUniversalTime().Ticks, Guid.NewGuid().ToString("N"));
            File.Copy(setup, plan.Package);
            InstalledUpdateHost.VerifyInstaller(plan);
            InstalledUpdateHost.CopyHelper(plan, TestContext.Current.CancellationToken);
            Assert.False(File.Exists(Path.Combine(plan.Staged, "settings.ini")));
            Assert.False(Directory.Exists(Path.Combine(plan.Staged, "fonts")));
            plan.Save();
            using (var helper = await WindowsUpdateHost.LaunchHelperAsync(plan))
            {
                Assert.False(File.Exists(plan.JournalFile));
                Assert.Equal(original, Hash(exe));
                parent.StandardInput.WriteLine(); parent.StandardInput.Flush();
                await parent.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                await helper.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
                Assert.Equal(1, helper.ExitCode);
                Assert.False(File.Exists(plan.JournalFile));
                Assert.Equal(original, Hash(exe));
            }
            phases["realCopiedHelperNoConsent"] = "refused; original unchanged";
            Assert.Equal(1, await InstalledUpdateHost.ApplyAsync(plan, _ => throw new InvalidOperationException("No consent must never launch Setup")));
            Assert.Equal(original, Hash(exe));
            File.WriteAllText(plan.ConsentFile, plan.Nonce);
            foreach (var code in new[] { 2, 4 })
            {
                bool? restart = null;
                var result = await InstalledUpdateHost.ApplyAsync(plan, _ => ExitProcess(code), handshake => { restart = handshake; return Task.CompletedTask; });
                Assert.Equal(code == 2 ? 2 : 4, result);
                Assert.False(restart);
                Assert.Equal(original, Hash(exe));
                phases[code == 2 ? "cancelled" : "failed"] = "original package verified before restart; user files preserved";
            }
            File.AppendAllText(plan.Package, "tampered");
            Assert.Equal(1, await InstalledUpdateHost.ApplyAsync(plan, _ => throw new InvalidOperationException("Tampered Setup must not launch"), _ => Task.CompletedTask));
            Assert.Equal(original, Hash(exe));
            File.Copy(setup, plan.Package, true);
            phases["tampered"] = "refused";
            if (cleanupFixture)
            {
                File.AppendAllText(Path.Combine(root, protectedObsolete[0]), "user modification");
                protectedHashes = protectedObsolete.ToDictionary(n => n, n => Hash(Path.Combine(root, n)));
            }
            var restarted = false;
            Assert.Equal(0, await InstalledUpdateHost.ApplyAsync(plan, start =>
            {
                start.ArgumentList.Add("/VERYSILENT"); start.ArgumentList.Add("/SUPPRESSMSGBOXES"); start.ArgumentList.Add("/NOICONS");
                start.CreateNoWindow = true; start.WindowStyle = ProcessWindowStyle.Hidden;
                return Process.Start(start);
            }, handshake => { restarted = handshake; return Task.CompletedTask; }));
            Assert.True(restarted);
            InstalledUpdateHost.VerifyInstalledResult(plan);
            Assert.True(WindowsInstallation.IsInstalled(exe));
            WindowsUpdateHost.CheckVersion(exe, new(1, 0, 2));
            var updatedExeHash = Hash(exe);
            foreach (var file in users) Assert.Equal(saved[file], Hash(Path.Combine(root, file)));
            Assert.Equal(oldPortable, PortableRegistrationSnapshot());
            phases["upgrade"] = "actual 1.0.1 -> 1.0.2; registry/version/all manifest hashes verified";
            if (cleanupFixture)
            {
                Assert.Equal(legacyOwnership, File.Exists(Path.Combine(root, "lib/obsolete-owned.dll")));
                foreach (var file in protectedObsolete) Assert.Equal(protectedHashes![file], Hash(Path.Combine(root, file)));
                Assert.Equal(0, await RunSetup(setup, root, Path.Combine(evidence, "maintenance-preserves.log")));
                foreach (var file in protectedObsolete) Assert.Equal(protectedHashes![file], Hash(Path.Combine(root, file)));
                phases["obsoleteCleanup"] = legacyOwnership
                    ? "no recorded ownership hash: every obsolete file retained after upgrade and maintenance"
                    : "real old Inno records: unchanged obsolete removed; modified/photo/preset/settings preserved after upgrade and same-version maintenance";
            }
            Assert.NotEqual(0, await RunSetup(oldSetup, root, Path.Combine(evidence, "downgrade-blocked.log")));
            WindowsUpdateHost.CheckVersion(exe, new(1, 0, 2));
            phases["downgrade"] = "older Setup refused; current version unchanged";
            phases["helperFiles"] = Directory.GetFiles(plan.Staged, "*", SearchOption.AllDirectories).Length;
            phases["preserved"] = saved;
            Assert.Equal(0, await RunSetup(Path.Combine(root, "unins000.exe"), root, Path.Combine(evidence, "uninstall.log")));
            Assert.False(RegistryKeyExists(WindowsInstallation.RegistryPath));
            Assert.False(RegistryKeyExists(@"Software\Picvium\Installed\Capabilities"));
            Assert.False(File.Exists(exe));
            Assert.False(File.Exists(Path.Combine(shortcutRoot, "start-menu", "Picvium.lnk")));
            foreach (var file in users) Assert.Equal(saved[file], Hash(Path.Combine(root, file)));
            if (cleanupFixture)
            {
                // Inno's first uninstall process can exit before the second phase restores preserved files.
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while ((Directory.Exists(Path.Combine(root, ".picvium-preserved-uninstall"))
                    || protectedObsolete.Any(file => !File.Exists(Path.Combine(root, file)))) && DateTime.UtcNow < deadline)
                    await Task.Delay(25, TestContext.Current.CancellationToken);
                foreach (var file in protectedObsolete) Assert.Equal(protectedHashes![file], Hash(Path.Combine(root, file)));
                Assert.False(Directory.Exists(Path.Combine(root, ".picvium-preserved-uninstall")));
                phases["oldUninstallRecords"] = "modified/photo/preset/settings restored byte-for-byte despite original Inno file records; preservation staging removed";
            }
            Assert.Equal(oldPortable, PortableRegistrationSnapshot());
            phases["uninstall"] = "own files/registration removed; user files and portable registration unchanged";
            var portable = Path.Combine(root, "portable-copy"); Directory.CreateDirectory(portable);
            adoptedRoot = portable;
            var portableExe = Path.Combine(portable, "Picvium.exe"); File.WriteAllText(portableExe, "unowned portable fixture");
            string[] existingUsers = ["settings.ini", "portable.flag", "photo.jpg", "themes/custom.theme", "presets/keep.preset", "lib/user-extension.dll"];
            foreach (var name in existingUsers)
            {
                var file = Path.Combine(portable, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "pre-existing user file " + name);
            }
            var existingHashes = existingUsers.ToDictionary(n => n, n => Hash(Path.Combine(portable, n)));
            Assert.Equal(0, await RunSetup(setup, portable, Path.Combine(evidence, "existing-folder-install.log")));
            Assert.True(WindowsInstallation.IsInstalled(portableExe));
            Assert.Equal(updatedExeHash, Hash(portableExe));
            foreach (var file in existingUsers) Assert.Equal(existingHashes[file], Hash(Path.Combine(portable, file)));
            Assert.Equal(oldPortable, PortableRegistrationSnapshot());
            Assert.Equal(0, await RunSetup(setup, portable, Path.Combine(evidence, "existing-folder-maintenance.log")));
            foreach (var file in existingUsers) Assert.Equal(existingHashes[file], Hash(Path.Combine(portable, file)));
            Assert.Equal(0, await RunSetup(Path.Combine(portable, "unins000.exe"), portable, Path.Combine(evidence, "existing-folder-uninstall.log")));
            Assert.False(RegistryKeyExists(WindowsInstallation.RegistryPath));
            Assert.False(File.Exists(portableExe));
            foreach (var file in existingUsers) Assert.Equal(existingHashes[file], Hash(Path.Combine(portable, file)));
            Assert.Equal(oldPortable, PortableRegistrationSnapshot());
            phases["existingFolder"] = "existing EXE replaced; settings/custom theme/preset/image/portable flag/unowned library unchanged through install, maintenance and uninstall";
            File.WriteAllText(Path.Combine(evidence, "upgrade-results.json"), JsonSerializer.Serialize(phases, UpdatePackage.JsonOptions));
        }
        finally
        {
            if (adoptedRoot is not null && WindowsInstallation.IsInstalled(Path.Combine(adoptedRoot, "Picvium.exe")) && File.Exists(Path.Combine(adoptedRoot, "unins000.exe")))
                await RunSetup(Path.Combine(adoptedRoot, "unins000.exe"), adoptedRoot, Path.Combine(evidence, "cleanup-existing-folder-uninstall.log"));
            // Use the application's real uninstaller, only for the exact new test root, even after assertion failures.
            if (WindowsInstallation.IsInstalled(Path.Combine(root, "Picvium.exe")) && File.Exists(Path.Combine(root, "unins000.exe")))
                await RunSetup(Path.Combine(root, "unins000.exe"), root, Path.Combine(evidence, "cleanup-uninstall.log"));
            // Retain test files/logs as evidence; never recursively clean a user installation.
            File.WriteAllText(Path.Combine(evidence, "integration-paths.json"), JsonSerializer.Serialize(new { root, workspace }, UpdatePackage.JsonOptions));
        }
    }

    private static Process ExitProcess(int code)
    {
        var start = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var arg in new[] { "-NoProfile", "-Command", "exit " + code }) start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }

    private static async Task<int> RunSetup(string file, string root, string log, bool noIcons = true)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var arg in new[] { "/CURRENTUSER", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=" + root, "/LOG=" + log }) start.ArgumentList.Add(arg);
        if (noIcons) start.ArgumentList.Add("/NOICONS");
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        return process.ExitCode;
    }
    private static string Hash(string file) { using var input = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(input)); }
    private static bool RegistryKeyExists(string key) { using var open = Registry.CurrentUser.OpenSubKey(key); return open is not null; }
    private static string PortableRegistrationSnapshot()
    {
        var values = new SortedDictionary<string, string>();
        void Read(string path)
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            if (key is null) return;
            foreach (var name in key.GetValueNames()) values[path + "/" + name] = JsonSerializer.Serialize(key.GetValue(name));
            foreach (var child in key.GetSubKeyNames()) if (child != "Installed") Read(path + "\\" + child);
        }
        Read(@"Software\Picvium");
        Read(@"Software\Classes\Applications\Picvium.exe");
        using var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes");
        if (classes is not null) foreach (var child in classes.GetSubKeyNames().Where(n => n.StartsWith("Picvium.Image.", StringComparison.Ordinal))) Read(@"Software\Classes\" + child);
        return JsonSerializer.Serialize(values);
    }
}
