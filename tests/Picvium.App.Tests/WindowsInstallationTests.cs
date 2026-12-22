using System.Runtime.Versioning;
using Picvium.App.Platform;
using Picvium.App.Tests.Platform;

namespace Picvium.App.Tests;

[SupportedOSPlatform("windows")]
public sealed class WindowsInstallationTests
{
    [Fact]
    public void InstallationRequiresTheExactAppIdRegisteredRootAndExecutable()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("picvium-installed-").FullName;
        try
        {
            using var hive = new PrivateRegistryHive(Path.Combine(folder, "user.dat"));
            var installed = Path.Combine(folder, "installed", "Picvium.exe");
            var portable = Path.Combine(folder, "portable", "Picvium.exe");
            foreach (var exe in new[] { installed, portable }) { Directory.CreateDirectory(Path.GetDirectoryName(exe)!); File.WriteAllText(exe, "test"); }
            using var key = hive.Root.CreateSubKey(WindowsInstallation.RegistryPath);
            key.SetValue("InstallLocation", Path.GetDirectoryName(installed)!);
            key.SetValue("PicviumExecutable", installed);
            Assert.False(WindowsInstallation.Matches(hive.Root, installed));
            key.SetValue("PicviumAppId", WindowsInstallation.AppId);
            Assert.True(WindowsInstallation.Matches(hive.Root, installed));
            Assert.False(WindowsInstallation.Matches(hive.Root, portable));
            key.SetValue("PicviumExecutable", portable);
            Assert.False(WindowsInstallation.Matches(hive.Root, installed));
            Assert.False(WindowsInstallation.Matches(hive.Root, portable));
        }
        finally { for (var i = 0; i < 20; i++) try { Directory.Delete(folder, true); break; } catch (IOException) { Thread.Sleep(50); } }
    }

    [Fact]
    public void InstalledAndPortableAssociationsCoexistAndUnregisterIndependently()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("picvium-assoc-coexist-").FullName;
        try
        {
            using var hive = new PrivateRegistryHive(Path.Combine(folder, "user.dat"));
            var portableExe = Path.Combine(folder, "portable", "Picvium.exe");
            var installedExe = Path.Combine(folder, "installed", "Picvium.exe");
            foreach (var exe in new[] { portableExe, installedExe }) { Directory.CreateDirectory(Path.GetDirectoryName(exe)!); File.WriteAllText(exe, "test"); }
            var portable = new FileAssociationRegistrar(hive.Root);
            var installed = new FileAssociationRegistrar(hive.Root, installed: true);
            AssociationType[] types = [new("png", "PNG"), new("jpg", "JPEG")];
            portable.Register(portableExe, types, "portable");
            installed.Register(installedExe, types, "installed");
            Assert.Equal(portableExe, portable.Registration().Executable);
            Assert.Equal(installedExe, installed.Registration().Executable);
            using (var command = hive.Root.OpenSubKey(@"Software\Classes\Applications\Picvium.exe\shell\open\command"))
                Assert.Equal(FileAssociationRegistrar.Command(portableExe), command!.GetValue(""));
            installed.Unregister(types.Select(t => t.Extension), installedExe);
            Assert.Equal(portableExe, portable.Registration().Executable);
            Assert.Null(installed.Registration().Executable);
            using (var openWith = hive.Root.OpenSubKey(@"Software\Classes\.png\OpenWithProgids"))
            {
                Assert.Contains("Picvium.Image.png", openWith!.GetValueNames());
                Assert.DoesNotContain("Picvium.Installed.Image.png", openWith.GetValueNames());
            }
            installed.Register(installedExe, types, "installed");
            portable.Unregister(types.Select(t => t.Extension), portableExe);
            Assert.Equal(installedExe, installed.Registration().Executable);
            Assert.Null(portable.Registration().Executable);
            using var registered = hive.Root.OpenSubKey(@"Software\RegisteredApplications");
            Assert.Equal(@"Software\Picvium\Installed\Capabilities", registered!.GetValue("Picvium.Installed"));
        }
        finally { for (var i = 0; i < 20; i++) try { Directory.Delete(folder, true); break; } catch (IOException) { Thread.Sleep(50); } }
    }
}
