using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Picvium.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Picvium.Core.Updates;

namespace Picvium.App.Platform;

/// <summary>Installation identity is a registry claim tied to this exact executable, never a folder-name heuristic.</summary>
internal static class WindowsInstallation
{
    internal static string AppId { get; } = typeof(WindowsInstallation).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "PicviumInstallerAppId").Value!;
    internal static string RegistryPath => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId + "_is1";
    internal static string MutexName => AppId + ".Running";
    internal static bool IsInstalled(string? executable)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return Matches(Registry.LocalMachine, executable) || Matches(Registry.CurrentUser, executable); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { return false; }
    }

    [SupportedOSPlatform("windows")]
    internal static bool Matches(RegistryKey registry, string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable)
            || !Path.GetFileName(executable).Equals("Picvium.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable)) return false;
        using var key = registry.OpenSubKey(RegistryPath);
        if (key?.GetValue("PicviumAppId") is not string id || id != AppId
            || key.GetValue("PicviumExecutable") is not string registered
            || key.GetValue("InstallLocation") is not string root || !Path.IsPathFullyQualified(root)) return false;
        return FileAssociations.SamePath(registered, executable)
            && FileAssociations.SamePath(Path.Combine(root, "Picvium.exe"), executable);
    }

    internal static int RegisterAssociations(bool remove)
    {
        if (!OperatingSystem.IsWindows() || !IsInstalled(Environment.ProcessPath)) return 2;
        try
        {
            var types = ImageFormats.All.Where(f => f.IsAvailable).SelectMany(f => f.Extensions.Select(e =>
                new AssociationType(e, "Picvium " + f.Name))).DistinctBy(t => t.Extension).OrderBy(t => t.Extension).ToArray();
            var registrar = new FileAssociationRegistrar(Registry.CurrentUser, installed: true);
            if (remove)
            {
                // Another installed copy may own this per-user association namespace.
                var registered = registrar.Registration().Executable;
                if (registered is not null && !FileAssociations.SamePath(registered, Environment.ProcessPath)) return 0;
                registrar.Unregister(types.Select(t => t.Extension), Environment.ProcessPath);
            }
            else registrar.Register(Environment.ProcessPath!, types, "Picvium image viewer and editor");
            FileAssociations.NotifyChanged();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { System.Diagnostics.Trace.TraceError($"Installed associations: {ex}"); return 3; }
    }

    internal static int PrunePreviousPackage(string previousManifest, string preservedList, string expectedHash)
    {
        if (!IsInstalled(Environment.ProcessPath)) return 2; // Never run this operation on a portable copy.
        try
        {
            var kept = PruneObsoleteFiles(AppContext.BaseDirectory, previousManifest, WindowsUpdateHost.CurrentVersion, expectedHash);
            File.WriteAllLines(preservedList, kept, new UTF8Encoding(true));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { System.Diagnostics.Trace.TraceError($"Installed obsolete files: {ex}"); return 3; }
    }

    // Reuse the existing package manifest, ownership rules and hash checks. No wildcard deletion or new ownership store.
    internal static string[] PruneObsoleteFiles(string root, string previousManifest, Version currentVersion, string expectedHash)
    {
        UpdatePackage.RejectLinks(previousManifest);
        byte[] bytes;
        using (var input = new FileStream(previousManifest, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (input.Length > 2 * 1024 * 1024) throw new InvalidDataException("Previous manifest is too large.");
            bytes = new byte[checked((int)input.Length)]; input.ReadExactly(bytes);
        }
        var ownershipConfirmed = expectedHash != "-";
        if (ownershipConfirmed && (!UpdateRelease.IsHash(expectedHash) || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Previous ownership manifest changed after installation.");
        PackageManifest previous;
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var version = UpdateRelease.ParseVersion(json.RootElement.GetProperty("version").GetString() ?? "");
            if (version > currentVersion) throw new InvalidDataException("Cannot clean a newer installation.");
            using var input = new MemoryStream(bytes);
            previous = UpdatePackage.ReadManifest(input, version, allowLegacyLanguageFiles: true);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new InvalidDataException("Invalid previous manifest.", ex); }
        using var currentInput = File.OpenRead(UpdatePackage.Inside(root, UpdatePackage.ManifestPath));
        var current = UpdatePackage.ReadManifest(currentInput, currentVersion);
        UpdatePackage.VerifyDirectory(root, current, CancellationToken.None); // Only after a complete successful install.
        var present = current.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var imageExtensions = ImageFormats.All.SelectMany(f => f.Extensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = new List<string>();
        foreach (var file in previous.Files.Where(f => !present.Contains(f.Path)))
        {
            try
            {
                var path = UpdatePackage.Inside(root, file.Path);
                if (!File.Exists(path)) continue;
                var parts = file.Path.Split('/');
                if (!ownershipConfirmed || parts.Any(p => p.Equals("presets", StringComparison.OrdinalIgnoreCase) || p.Equals("data", StringComparison.OrdinalIgnoreCase))
                    || Path.GetFileName(path).StartsWith("settings.", StringComparison.OrdinalIgnoreCase)
                    || imageExtensions.Contains(Path.GetExtension(path).TrimStart('.')))
                { kept.Add(file.Path); continue; }
                // Deny writes during the check and deletion. In-use, replaced or modified files stay in place.
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (input.Length != file.Size || !Convert.ToHexString(SHA256.HashData(input)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                { kept.Add(file.Path); continue; }
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { kept.Add(file.Path); System.Diagnostics.Trace.TraceWarning($"Preserved obsolete package file {file.Path}: {ex.Message}"); }
        }
        return kept.ToArray();
    }
}
