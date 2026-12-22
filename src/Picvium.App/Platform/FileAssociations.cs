using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Picvium.App.Platform;

internal enum AssociationState { NotRegistered, Registered, RegisteredElsewhere }

/// <summary>What is registered now and where Windows currently opens each supported extension with Picvium.</summary>
internal sealed record AssociationStatus(AssociationState State, string? RegisteredPath, IReadOnlyList<string> Extensions,
    IReadOnlyList<string> DefaultExtensions);

/// <summary>One extension to offer, with the type name shown by Explorer for Picvium's ProgID.</summary>
internal sealed record AssociationType(string Extension, string TypeName);

/// <summary>
/// Per-user registration of the supported image types (T-WIN-02, WINDOWS_ASSOCIATIONS.md). Picvium only adds its own
/// ProgIDs, "Open with" entries, Capabilities and RegisteredApplications value; it never writes an extension's default,
/// UserChoice or its hash. Choosing Picvium as the default stays a user step in Windows Settings, which Windows
/// requires since Windows 8 (IApplicationAssociationRegistration only supports querying).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class FileAssociationRegistrar
{
    public const string RegisteredName = "Picvium";
    private const string Classes = @"Software\Classes";
    private string CapabilitiesPath => _installed ? @"Software\Picvium\Installed\Capabilities" : @"Software\Picvium\Capabilities";
    private string MarkerPath => _installed ? @"Software\Picvium\Installed\FileAssociations" : @"Software\Picvium\FileAssociations";
    internal string ApplicationName => _installed ? "Picvium.Installed" : RegisteredName;
    private const string RegisteredApplications = @"Software\RegisteredApplications";
    // Icon files keep showing their own picture in Explorer when Picvium is their default.
    private static readonly HashSet<string> SelfIconExtensions = new(["ico", "cur", "ani"], StringComparer.Ordinal);
    private readonly RegistryKey _root;
    private readonly bool _installed;

    /// <param name="root">HKEY_CURRENT_USER, or a private test hive standing in for it.</param>
    public FileAssociationRegistrar(RegistryKey root, bool installed = false) { _root = root; _installed = installed; }

    public static string ProgId(string extension) => "Picvium.Image." + extension;
    private string Id(string extension) => _installed ? "Picvium.Installed.Image." + extension : ProgId(extension);

    public static string Command(string executable) => $"\"{executable}\" \"%1\"";

    [GeneratedRegex("^[a-z0-9]{1,16}$", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionPattern();

    /// <summary>The executable and extensions of the current registration, from Picvium's own record.</summary>
    public (string? Executable, IReadOnlyList<string> Extensions) Registration()
    {
        using var marker = _root.OpenSubKey(MarkerPath);
        var executable = marker?.GetValue("ExecutablePath") as string;
        var extensions = (marker?.GetValue("Extensions") as string[] ?? []).Where(e => ExtensionPattern().IsMatch(e)).ToArray();
        return (string.IsNullOrWhiteSpace(executable) ? null : executable, extensions);
    }

    /// <summary>Registers (or moves) Picvium for exactly <paramref name="types"/>; a failure restores the previous registration.</summary>
    public void Register(string executable, IReadOnlyList<AssociationType> types, string description)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new FileNotFoundException("The Picvium executable to register was not found.", executable);
        if (types.Count == 0 || types.Any(t => !ExtensionPattern().IsMatch(t.Extension) || string.IsNullOrWhiteSpace(t.TypeName))
            || types.Select(t => t.Extension).Distinct(StringComparer.Ordinal).Count() != types.Count)
            throw new ArgumentException("Extensions must be distinct lower-case letters or digits.", nameof(types));
        var previous = Registration();
        var previousTypes = previous.Extensions.Select(e => ReadType(e)).OfType<AssociationType>().ToArray();
        try
        {
            Write(executable, types, description);
            foreach (var stale in previous.Extensions.Except(types.Select(t => t.Extension), StringComparer.Ordinal))
                RemoveExtension(stale);
            if (previous.Executable is { } old && !string.Equals(Path.GetFileName(old), Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase))
                RemoveApplication(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Put back exactly what Picvium had before; never leave a half-written registration behind.
            try
            {
                RemoveAll(types.Select(t => t.Extension).Concat(previous.Extensions), executable);
                if (previous.Executable is { } old && previousTypes.Length == previous.Extensions.Count && File.Exists(old))
                    Write(old, previousTypes, description);
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Trace.TraceError($"File association rollback failed: {rollback}");
            }
            throw;
        }
    }

    /// <summary>Removes everything Picvium registered (including <paramref name="knownExtensions"/>) and nothing else.</summary>
    public void Unregister(IEnumerable<string> knownExtensions, string? executable)
    {
        var previous = Registration();
        RemoveAll(previous.Extensions.Concat(knownExtensions), previous.Executable ?? executable);
        if (executable is not null) RemoveApplication(executable);
    }

    private void Write(string executable, IReadOnlyList<AssociationType> types, string description)
    {
        var command = Command(executable);
        var icon = $"\"{executable}\",0";
        foreach (var type in types)
        {
            using (var progId = _root.CreateSubKey(Classes + "\\" + Id(type.Extension)))
            {
                progId.SetValue("", type.TypeName);
                progId.SetValue("FriendlyTypeName", type.TypeName);
                using (var defaultIcon = progId.CreateSubKey("DefaultIcon"))
                    defaultIcon.SetValue("", SelfIconExtensions.Contains(type.Extension) ? "%1" : icon);
                using var open = progId.CreateSubKey(@"shell\open\command");
                open.SetValue("", command);
            }
            using var openWith = _root.CreateSubKey($@"{Classes}\.{type.Extension}\OpenWithProgids");
            openWith.SetValue(Id(type.Extension), Array.Empty<byte>(), RegistryValueKind.None);
        }
        // Applications\Picvium.exe is shared by every copy with that file name. The installed identity uses
        // its distinct ProgIDs/Capabilities instead, leaving an existing portable Open-with command intact.
        if (!_installed) using (var application = _root.CreateSubKey($@"{Classes}\Applications\{Path.GetFileName(executable)}"))
        {
            application.SetValue("FriendlyAppName", RegisteredName);
            using (var open = application.CreateSubKey(@"shell\open\command")) open.SetValue("", command);
            using var supported = application.CreateSubKey("SupportedTypes");
            foreach (var name in supported.GetValueNames()) supported.DeleteValue(name, false);
            foreach (var type in types) supported.SetValue("." + type.Extension, "");
        }
        _root.DeleteSubKeyTree(CapabilitiesPath, throwOnMissingSubKey: false);
        using (var capabilities = _root.CreateSubKey(CapabilitiesPath))
        {
            capabilities.SetValue("ApplicationName", "Picvium");
            capabilities.SetValue("ApplicationDescription", description);
            capabilities.SetValue("ApplicationIcon", icon);
            using var files = capabilities.CreateSubKey("FileAssociations");
            foreach (var type in types) files.SetValue("." + type.Extension, Id(type.Extension));
        }
        using (var registered = _root.CreateSubKey(RegisteredApplications))
            registered.SetValue(ApplicationName, CapabilitiesPath);
        using var marker = _root.CreateSubKey(MarkerPath);
        marker.SetValue("ExecutablePath", executable);
        marker.SetValue("Extensions", types.Select(t => t.Extension).ToArray(), RegistryValueKind.MultiString);
        marker.SetValue("Version", 1, RegistryValueKind.DWord);
    }

    private AssociationType? ReadType(string extension)
    {
        using var key = _root.OpenSubKey(Classes + "\\" + Id(extension));
        return key?.GetValue("") is string name && name.Length > 0 ? new(extension, name) : null;
    }

    private void RemoveAll(IEnumerable<string> extensions, string? executable)
    {
        foreach (var extension in extensions.Where(e => ExtensionPattern().IsMatch(e)).Distinct(StringComparer.Ordinal))
            RemoveExtension(extension);
        if (executable is not null) RemoveApplication(executable);
        _root.DeleteSubKeyTree(CapabilitiesPath, throwOnMissingSubKey: false);
        using (var registered = _root.OpenSubKey(RegisteredApplications, writable: true))
            registered?.DeleteValue(ApplicationName, throwOnMissingValue: false);
        _root.DeleteSubKeyTree(MarkerPath, throwOnMissingSubKey: false);
        if (_installed) DeleteIfEmpty(@"Software\Picvium\Installed");
        DeleteIfEmpty(@"Software\Picvium");
    }

    private void RemoveExtension(string extension)
    {
        _root.DeleteSubKeyTree(Classes + "\\" + Id(extension), throwOnMissingSubKey: false);
        var openWithPath = $@"{Classes}\.{extension}\OpenWithProgids";
        using (var openWith = _root.OpenSubKey(openWithPath, writable: true))
            openWith?.DeleteValue(Id(extension), throwOnMissingValue: false);
        // Only keys left empty by removing Picvium's value are pruned; any other program's data keeps them.
        DeleteIfEmpty(openWithPath);
        DeleteIfEmpty($@"{Classes}\.{extension}");
        using (var files = _root.OpenSubKey(CapabilitiesPath + @"\FileAssociations", writable: true))
            files?.DeleteValue("." + extension, throwOnMissingValue: false);
        using var marker = _root.OpenSubKey(MarkerPath);
        if (!_installed && marker?.GetValue("ExecutablePath") is string executable)
        {
            using var supported = _root.OpenSubKey($@"{Classes}\Applications\{Path.GetFileName(executable)}\SupportedTypes", writable: true);
            supported?.DeleteValue("." + extension, throwOnMissingValue: false);
        }
    }

    /// <summary>Removes Applications\name.exe only when it opens that Picvium executable (Windows may have created it).</summary>
    private void RemoveApplication(string executable)
    {
        if (_installed) return;
        var path = $@"{Classes}\Applications\{Path.GetFileName(executable)}";
        using (var command = _root.OpenSubKey(path + @"\shell\open\command"))
        {
            if (command?.GetValue("") is not string text || !text.Contains(executable, StringComparison.OrdinalIgnoreCase)) return;
        }
        _root.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        DeleteIfEmpty($@"{Classes}\Applications");
    }

    private void DeleteIfEmpty(string path)
    {
        using (var key = _root.OpenSubKey(path))
        {
            if (key is null || key.SubKeyCount > 0 || key.ValueCount > 0) return;
        }
        _root.DeleteSubKey(path, throwOnMissingSubKey: false);
    }
}

/// <summary>
/// Operating-system side of the associations: the registry root, the effective default query and the Settings page.
/// Each is a replaceable delegate so tests run against a private hive without touching the user's registry or Settings.
/// </summary>
internal static class FileAssociations
{
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>The executable to register: the running Picvium (portable copies register where they are).</summary>
    public static Func<string?> ExecutablePath { get; set; } = () => Environment.ProcessPath;

    [SupportedOSPlatform("windows")]
    public static Func<RegistryKey> Root { get; set; } = () => Registry.CurrentUser;

    /// <summary>The executable Windows currently opens the extension with (UserChoice included), or null.</summary>
    public static Func<string, string?> QueryDefaultExecutable { get; set; } = QueryWithShell;

    /// <summary>Opens the Windows default-apps page, directly on Picvium where the OS supports it.</summary>
    public static Action<string> OpenSettings { get; set; } = uri => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });

    /// <summary>Tells Explorer to re-read associations after Picvium changed its own entries.</summary>
    public static Action NotifyChanged { get; set; } = NotifyWithShell;

    /// <summary>
    /// Windows 11 22H2 (build 22621) and later accept registeredAppUser for per-user RegisteredApplications;
    /// older builds open the general default-apps page instead.
    /// </summary>
    public static string SettingsUri => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)
        ? "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(
            WindowsInstallation.IsInstalled(ExecutablePath()) ? "Picvium.Installed" : FileAssociationRegistrar.RegisteredName)
        : "ms-settings:defaultapps";

    /// <summary>Registration state and the extensions whose effective default is this executable.</summary>
    [SupportedOSPlatform("windows")]
    public static AssociationStatus Query(FileAssociationRegistrar registrar, string? executable, IReadOnlyList<string> supported)
    {
        var (path, extensions) = registrar.Registration();
        var state = path is null ? AssociationState.NotRegistered
            : SamePath(path, executable) ? AssociationState.Registered : AssociationState.RegisteredElsewhere;
        var defaults = executable is null ? [] : supported.Where(e => SamePath(QueryDefaultExecutable(e), executable)).ToArray();
        return new(state, path, extensions, defaults);
    }

    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static string? QueryWithShell(string extension)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const int AssocStrExecutable = 2;
        const int AssocFNoTruncate = 0x20, AssocFInitIgnoreUnknown = 0x400;
        uint length = 1024;
        var buffer = new StringBuilder((int)length);
        var result = AssocQueryString(AssocFNoTruncate | AssocFInitIgnoreUnknown, AssocStrExecutable, "." + extension, "open", buffer, ref length);
        return result == 0 && buffer.Length > 0 ? buffer.ToString() : null;
    }

    private static void NotifyWithShell()
    {
        if (!OperatingSystem.IsWindows()) return;
        const int AssocChanged = 0x08000000, IdList = 0x0000;
        SHChangeNotify(AssocChanged, IdList, IntPtr.Zero, IntPtr.Zero);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string association, string? extra, StringBuilder? output, ref uint length);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
