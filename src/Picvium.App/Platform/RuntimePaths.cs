using Picvium.Core.Settings;

namespace Picvium.App.Platform;

internal sealed record RuntimePaths(bool IsPortable, string SettingsDirectory, string CacheDirectory, string LogsDirectory) : IRuntimePaths
{
    internal string? TemporaryDirectory { get; init; }

    public void EnsureSettingsDirectory()
    {
        if (Directory.Exists(SettingsDirectory)) return;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(SettingsDirectory);
        else Directory.CreateDirectory(SettingsDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static RuntimePaths Resolve(string appDirectory) => Resolve(appDirectory,
        WindowsInstallation.IsInstalled(Path.Combine(appDirectory, "Picvium.exe")),
        Profile("APPDATA", Environment.SpecialFolder.ApplicationData),
        Profile("LOCALAPPDATA", Environment.SpecialFolder.LocalApplicationData));

    internal static RuntimePaths Resolve(string appDirectory, bool installed, string roaming, string local)
    {
        var app = Path.GetFullPath(appDirectory);
        var data = Path.Combine(Path.GetFullPath(local), "PICVIUM");
        // Distribution kind selects update assets, never the shared per-user settings location.
        return new(!installed || File.Exists(Path.Combine(app, "portable.flag")),
            Path.Combine(Path.GetFullPath(roaming), "PICVIUM"), Path.Combine(data, "cache"), Path.Combine(data, "logs"))
        { TemporaryDirectory = Path.Combine(data, "tmp") };
    }

    private static string Profile(string variable, Environment.SpecialFolder fallback)
    {
        // Windows provides these standard profile variables. Explicitly redirected profiles also let
        // isolated verification run without writing into the interactive user's settings.
        var path = Environment.GetEnvironmentVariable(variable);
        return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
            ? path : Environment.GetFolderPath(fallback);
    }

    internal static void ConfigureProcessStorage(string appDirectory)
    {
        var temporary = Resolve(appDirectory).TemporaryDirectory!;
        Directory.CreateDirectory(temporary);
        // Engine caches, editor snapshots, AI workspaces and child update helpers use LocalAppData.
        Environment.SetEnvironmentVariable("TEMP", temporary);
        Environment.SetEnvironmentVariable("TMP", temporary);
    }
}
