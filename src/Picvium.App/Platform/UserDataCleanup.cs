using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Picvium.Core.Updates;
using Picvium.Core.Settings;

namespace Picvium.App.Platform;

/// <summary>Only the uninstaller's explicit opt-in invokes this bounded, current-user cleanup.</summary>
internal static partial class UserDataCleanup
{
    internal static int Execute()
    {
        if (!OperatingSystem.IsWindows() || !WindowsInstallation.IsInstalled(Environment.ProcessPath)) return 2;
        try
        {
            var paths = RuntimePaths.Resolve(AppContext.BaseDirectory);
            // An over-the-shoulder elevation, missing Explorer or redirected/unknown profile is not consent
            // to delete the administrator's (or some other account's) data. Keep everything in that case.
            if (!IsInteractiveUser() || !FileAssociations.SamePath(paths.SettingsDirectory,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PICVIUM"))
                || !FileAssociations.SamePath(paths.CacheDirectory,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PICVIUM", "cache"))) return 2;
            RemoveKnownFiles(paths);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        { Trace.TraceWarning($"User data kept: {ex}"); return 3; }
    }

    internal static int RemoveKnownFiles(RuntimePaths paths)
    {
        using var settingsLock = SettingsWriteLock.Acquire(Path.Combine(paths.SettingsDirectory, "settings.ini"));
        var files = new List<string>();
        void Collect(string folder, Func<string, bool> owned)
        {
            UpdatePackage.RejectLinks(folder);
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder))
                if (owned(Path.GetFileName(file))) { UpdatePackage.RejectLinks(file); files.Add(file); }
        }
        Collect(paths.SettingsDirectory, name => name is "settings.ini" or "settings.ini.bak"
            || SettingsBackup().IsMatch(name));
        Collect(Path.Combine(paths.CacheDirectory, "icons"), name => IconCache().IsMatch(name));
        // Never recurse into images, themes, presets, update backups, editor snapshots, or other accounts.
        // The shared fileless lock also protects against an in-flight portable settings write.
        foreach (var file in files) File.Delete(file);
        return files.Count;
    }

    [GeneratedRegex(@"^settings\.(?:v[0-9]+\.bak(?:-[0-9a-f]{32})?|corrupt-[0-9T]+-[0-9a-f]{32})\.ini$", RegexOptions.CultureInvariant)]
    private static partial Regex SettingsBackup();
    [GeneratedRegex(@"^v1-[0-9]+-[sp]-[0-9a-f]{64}\.png$", RegexOptions.CultureInvariant)]
    private static partial Regex IconCache();

    [SupportedOSPlatform("windows")]
    private static bool IsInteractiveUser()
    {
        var shell = GetShellWindow();
        if (shell == 0) return false;
        GetWindowThreadProcessId(shell, out var pid);
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid || !OpenProcessToken(process, 0x0008, out var token)) return false;
        using (token)
        using (var shellUser = new WindowsIdentity(token.DangerousGetHandle()))
        using (var current = WindowsIdentity.GetCurrent()) return current.User is { } user && user == shellUser.User;
    }

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
