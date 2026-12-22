using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;
using Picvium.App.Platform;
using Picvium.Core.Settings;
using Picvium.Core.Updates;

namespace Picvium.App.Tests;

public sealed class InstalledFinalPolicyTests
{
    [Fact(Explicit = true)]
    public async Task Private102To103HelperConsentAndSetupPreserveSharedSettingsAndUserFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        var expected = Environment.GetEnvironmentVariable("PICVIUM_TEST_APP_ID");
        Assert.True(expected?.StartsWith("Picvium.Installed.verify-", StringComparison.Ordinal) == true);
        Assert.Equal(expected, WindowsInstallation.AppId); // Never use the real user's installation identity.
        var oldSetup = Environment.GetEnvironmentVariable("PICVIUM_TEST_OLD_SETUP")!;
        var setup = Environment.GetEnvironmentVariable("PICVIUM_TEST_SETUP")!;
        var evidence = Environment.GetEnvironmentVariable("PICVIUM_TEST_INSTALL_EVIDENCE")!;
        using (var registered = Registry.CurrentUser.OpenSubKey(WindowsInstallation.RegistryPath)) Assert.Null(registered);
        var root = Directory.CreateTempSubdirectory("picvium-final-upgrade-").FullName;
        var workspace = Path.Combine(UpdatePlan.InstalledWorkspaceParent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            await Run(oldSetup, root, Path.Combine(evidence, "helper-install.log"));
            var exe = Path.Combine(root, "Picvium.exe");
            Assert.True(WindowsInstallation.IsInstalled(exe));
            WindowsUpdateHost.CheckVersion(exe, new(1, 0, 2));
            var paths = RuntimePaths.Resolve(root);
            Assert.False(paths.IsPortable);
            using (var settings = new SettingsStore(paths))
            {
                var loaded = await settings.LoadAsync(TestContext.Current.CancellationToken);
                await settings.SaveAsync(loaded.Settings with { Export = new() { JpegQuality = 67 } }, TestContext.Current.CancellationToken);
            }
            var shared = Path.Combine(paths.SettingsDirectory, "settings.ini"); var settingsHash = Hash(shared);
            var photo = Path.Combine(root, "photo.jpg"); File.WriteAllText(photo, "original user image");
            var release = new UpdateRelease(new(1, 0, 3), "1.0.3", "", new("PICVIUM_v103_Setup.exe",
                new("https://github.com/deuxdoom/PICVIUM/releases/download/1.0.3/PICVIUM_v103_Setup.exe"), new FileInfo(setup).Length, Hash(setup)), null)
                { PackageKind = UpdatePackageKind.Installed };
            var startParent = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true };
            foreach (var arg in new[] { "-NoProfile", "-Command", "$null=[Console]::ReadLine()" }) startParent.ArgumentList.Add(arg);
            using var parent = Process.Start(startParent)!;
            var plan = new UpdatePlan(root, workspace, "1.0.2", release, parent.Id, parent.StartTime.ToUniversalTime().Ticks, Guid.NewGuid().ToString("N"));
            File.Copy(setup, plan.Package); InstalledUpdateHost.CopyHelper(plan, TestContext.Current.CancellationToken); plan.Save();
            using (var helper = await WindowsUpdateHost.LaunchHelperAsync(plan))
            {
                parent.StandardInput.WriteLine(); parent.StandardInput.Flush();
                await parent.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                await helper.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
                Assert.Equal(1, helper.ExitCode); Assert.False(File.Exists(plan.JournalFile));
                WindowsUpdateHost.CheckVersion(exe, new(1, 0, 2));
            }
            File.WriteAllText(plan.ConsentFile, plan.Nonce);
            var restarted = false;
            Assert.Equal(0, await InstalledUpdateHost.ApplyAsync(plan, start =>
            {
                foreach (var arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NOICONS" }) start.ArgumentList.Add(arg);
                return Process.Start(start);
            }, ready => { restarted = ready; return Task.CompletedTask; }));
            Assert.True(restarted); InstalledUpdateHost.VerifyInstalledResult(plan);
            Assert.Equal(settingsHash, Hash(shared)); Assert.Equal("original user image", File.ReadAllText(photo));
            await Run(Path.Combine(root, "unins000.exe"), root, Path.Combine(evidence, "helper-uninstall.log"));
            Assert.False(File.Exists(exe)); Assert.Equal(settingsHash, Hash(shared)); Assert.Equal("original user image", File.ReadAllText(photo));
            File.WriteAllText(Path.Combine(evidence, "helper-results.json"), System.Text.Json.JsonSerializer.Serialize(new
            { appId = expected, root, workspace, result = "PASS", copiedHelperNoConsent = "refused", setupUpgrade = "1.0.2 -> 1.0.3", sharedSettings = "preserved", image = "preserved", uninstall = "preserved settings" }));
        }
        finally
        {
            if (WindowsInstallation.IsInstalled(Path.Combine(root, "Picvium.exe")) && File.Exists(Path.Combine(root, "unins000.exe")))
                await Run(Path.Combine(root, "unins000.exe"), root, Path.Combine(evidence, "helper-cleanup.log"));
        }
    }

    private static async Task Run(string setup, string root, string log)
    {
        var start = new ProcessStartInfo(setup) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOICONS", "/DIR=" + root, "/LOG=" + log }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); Assert.Equal(0, process.ExitCode);
    }
    private static string Hash(string file) { using var stream = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(stream)); }
}
