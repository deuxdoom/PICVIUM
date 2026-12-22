using System.Diagnostics;
using System.Runtime.InteropServices;
using Picvium.Core.Updates;

namespace Picvium.App.Platform;

internal static class WindowsUpdateHost
{
    public const string Argument = "--apply-update";
    private static UpdatePlan? _approvedExit;
    internal static string? RecoveryDirectory { get; private set; }
    public static void ApproveExit(UpdatePlan plan) => _approvedExit = plan;
    public static void WriteExitConsent()
    {
        if (_approvedExit is not { } plan) return;
        try { Task.Run(() => File.WriteAllText(plan.ConsentFile, plan.Nonce)).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceError($"Update consent: {ex}"); }
    }
    public static Version CurrentVersion { get; } = new(typeof(Program).Assembly.GetName().Version!.ToString(3));
    public static bool IsSupported => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    internal static UpdatePackageKind PackageKind(string root) => !RuntimePaths.Resolve(root).IsPortable
        ? UpdatePackageKind.Installed : UpdatePackageKind.Portable;
    public static bool CanInstall(string root)
    {
        if (!IsSupported || !string.Equals(Path.GetFileName(Environment.ProcessPath), "Picvium.exe", StringComparison.OrdinalIgnoreCase)) return false;
        try { return File.Exists(UpdatePackage.Inside(root, UpdatePackage.ManifestPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static Task DiscardAsync(UpdatePlan plan) => Task.Run(() =>
    {
        plan.Validate();
        if (!File.Exists(plan.JournalFile) && Directory.Exists(plan.Workspace))
        { UpdatePackage.RejectLinks(plan.Workspace); Directory.Delete(plan.Workspace, true); }
    });

    public static async Task<UpdatePlan> PrepareAsync(string root, UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        if (!CanInstall(root)) throw new IOException("This build cannot install updates.");
        if (release.PackageKind != PackageKind(root)) throw new IOException("The release package does not match this installation.");
        if (release.PackageKind == UpdatePackageKind.Installed)
            return await InstalledUpdateHost.PrepareAsync(root, release, progress, token).ConfigureAwait(false);
        UpdatePackage.RejectLinks(root);
        var workspace = UpdatePackage.Inside(root, ".picvium-update/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            using var parent = Process.GetCurrentProcess();
            // Notes belong to the UI; a long translated changelog must not enlarge the helper's bounded plan.
            var plan = new UpdatePlan(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), workspace, CurrentVersion.ToString(3), release with { Notes = "" },
                Environment.ProcessId, parent.StartTime.ToUniversalTime().Ticks, Guid.NewGuid().ToString("N"));
            using var client = new UpdateClient();
            await client.DownloadAsync(release, plan.Package, new ForwardProgress<long>(bytes => progress?.Report(new(bytes, false))), token).ConfigureAwait(false);
            progress?.Report(new(release.Asset!.Size, true));
            await Task.Run(() => UpdatePackage.Extract(plan.Package, plan.Staged, release, token), token).ConfigureAwait(false);
            CheckVersion(Path.Combine(plan.Staged, "Picvium.exe"), release.Version);
            token.ThrowIfCancellationRequested();
            plan.Save();
            return plan;
        }
        catch { UpdatePackage.RejectLinks(workspace); Directory.Delete(workspace, true); throw; }
    }

    public static async Task<Process> LaunchHelperAsync(UpdatePlan plan)
    {
        plan.Validate(); CheckVersion(Path.Combine(plan.Staged, "Picvium.exe"), plan.Release.PackageKind == UpdatePackageKind.Installed
            ? UpdateRelease.ParseVersion(plan.CurrentVersion) : plan.Release.Version);
        var start = new ProcessStartInfo(Path.Combine(plan.Staged, "Picvium.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = plan.Staged };
        start.ArgumentList.Add(Argument); start.ArgumentList.Add(plan.PlanFile);
        var ready = UpdatePackage.Inside(plan.Workspace, "helper-ready.txt");
        if (File.Exists(ready)) File.Delete(ready);
        var process = Process.Start(start) ?? throw new IOException("Could not start the update helper.");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (process.HasExited) throw new IOException("The update helper could not initialize.");
                if (await IsReadyAsync(ready, plan.Nonce, timeout.Token).ConfigureAwait(false)) return process;
                await Task.Delay(100, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync().ConfigureAwait(false); }
            process.Dispose();
            throw new IOException("Could not prepare the update helper; Picvium remains open.", ex);
        }
    }

    internal static async Task<bool> IsReadyAsync(string path, string nonce, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return await File.ReadAllTextAsync(path, token).ConfigureAwait(false) == nonce; }
        // The helper/target can still be writing its marker when it first becomes visible.
        // Retry within the caller's existing deadline, keeping the app open until readiness is verified.
        catch (IOException) { return false; }
    }

    public static async Task<int> RunHelperAsync(string planFile)
    {
        UpdatePlan? plan = null;
        try
        {
            if (!IsSupported) throw new PlatformNotSupportedException();
            plan = UpdatePlan.Read(planFile);
            if (!Path.GetFullPath(Environment.ProcessPath!).Equals(Path.Combine(plan.Staged, "Picvium.exe"), StringComparison.OrdinalIgnoreCase))
                throw new IOException("The update helper is outside the verified package.");
            CheckVersion(Environment.ProcessPath!, plan.Release.PackageKind == UpdatePackageKind.Installed
                ? UpdateRelease.ParseVersion(plan.CurrentVersion) : plan.Release.Version);
            await File.WriteAllTextAsync(UpdatePackage.Inside(plan.Workspace, "helper-ready.txt"), plan.Nonce).ConfigureAwait(false);
            await WaitForParentAsync(plan).ConfigureAwait(false);
            if (plan.Release.PackageKind == UpdatePackageKind.Installed) return await InstalledUpdateHost.ApplyAsync(plan).ConfigureAwait(false);
            if (File.Exists(plan.JournalFile))
            {
                UpdateTransaction.Recover(plan);
                if (UpdateTransaction.ReadJournal(plan).State == "rolledBack") StartTarget(plan, false).Dispose();
                return 1;
            }
            await UpdateTransaction.ApplyAsync(plan, () => StartAndConfirmAsync(plan)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Updater: {ex}");
            if (plan is not null)
            {
                try
                {
                    File.WriteAllText(UpdatePackage.Inside(plan.Workspace, "error.txt"), ex.ToString());
                    // Before journal creation nothing changed. Otherwise start only a completely restored package.
                    if (plan.Release.PackageKind == UpdatePackageKind.Portable && File.Exists(plan.ConsentFile) && File.ReadAllText(plan.ConsentFile) == plan.Nonce
                        && (!File.Exists(plan.JournalFile) || UpdateTransaction.ReadJournal(plan).State == "rolledBack"))
                        StartTarget(plan, false).Dispose();
                }
                catch (Exception report) { Trace.TraceError($"Updater recovery report: {report}"); }
            }
            return 1;
        }
    }

    internal static async Task WaitForParentAsync(UpdatePlan plan)
    {
        if (plan.ParentId == Environment.ProcessId) throw new IOException("Helper cannot wait for itself.");
        try
        {
            using var parent = Process.GetProcessById(plan.ParentId);
            if (parent.StartTime.ToUniversalTime().Ticks != plan.ParentStartedUtcTicks) throw new IOException("Update parent was reused.");
            await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        }
        catch (ArgumentException) { } // The exact parent has already exited.
        if (!File.Exists(plan.ConsentFile) || File.ReadAllText(plan.ConsentFile) != plan.Nonce) throw new IOException("Exit was cancelled.");
    }

    internal static Process StartTarget(UpdatePlan plan, bool handshake)
    {
        var target = UpdatePackage.Inside(plan.Root, "Picvium.exe");
        var start = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = plan.Root };
        start.Environment["PICVIUM_UPDATE_RESULT"] = plan.PlanFile;
        start.Environment["PICVIUM_UPDATE_HELPER"] = Environment.ProcessId.ToString();
        if (handshake) start.Environment["PICVIUM_UPDATE_READY"] = plan.Nonce;
        else start.Environment.Remove("PICVIUM_UPDATE_READY");
        return Process.Start(start) ?? throw new IOException("Could not restart Picvium.");
    }

    internal static async Task StartAndConfirmAsync(UpdatePlan plan)
    {
        CheckVersion(UpdatePackage.Inside(plan.Root, "Picvium.exe"), plan.Release.Version);
        if (File.Exists(plan.ReadyFile)) File.Delete(plan.ReadyFile);
        using var process = StartTarget(plan, true);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (process.HasExited) throw new IOException("The new version exited before opening its window.");
                if (await IsReadyAsync(plan.ReadyFile, plan.Nonce, timeout.Token).ConfigureAwait(false)) return;
                await Task.Delay(100, timeout.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
            throw;
        }
    }

    // Called only after the normal window and preferences have initialized. All disk/process IO is on a worker.
    public static async Task<string?> FinishStartupAsync()
    {
        RecoveryDirectory = null;
        var path = Environment.GetEnvironmentVariable("PICVIUM_UPDATE_RESULT");
        var nonce = Environment.GetEnvironmentVariable("PICVIUM_UPDATE_READY");
        var helper = Environment.GetEnvironmentVariable("PICVIUM_UPDATE_HELPER");
        Environment.SetEnvironmentVariable("PICVIUM_UPDATE_RESULT", null);
        Environment.SetEnvironmentVariable("PICVIUM_UPDATE_READY", null);
        Environment.SetEnvironmentVariable("PICVIUM_UPDATE_HELPER", null);
        if (path is null) return null;
        try
        {
            var plan = UpdatePlan.Read(path);
            if (!Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar).Equals(plan.Root, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Restarted application path differs.");
            RecoveryDirectory = plan.Workspace;
            if (nonce == plan.Nonce && CurrentVersion == plan.Release.Version)
                await File.WriteAllTextAsync(plan.ReadyFile, nonce).ConfigureAwait(false);
            if (int.TryParse(helper, out var id) && id != Environment.ProcessId)
            {
                try { using var process = Process.GetProcessById(id); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false); }
                catch (ArgumentException) { }
            }
            if (plan.Release.PackageKind == UpdatePackageKind.Installed)
                return InstalledUpdateHost.FinishStartup(plan);
            var result = File.Exists(plan.JournalFile) ? UpdateTransaction.ReadJournal(plan).State : "rolledBack";
            if (result is "complete" or "rolledBack")
            {
                UpdatePackage.RejectLinks(plan.Workspace);
                try { Directory.Delete(plan.Workspace, true); } catch (IOException) { } // Antivirus may briefly hold the helper; retain the backup.
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or System.Text.Json.JsonException)
        { Trace.TraceError($"Update startup: {ex}"); return "recovery"; }
    }

    internal static void CheckVersion(string path, Version expected)
    {
        UpdatePackage.RejectLinks(path); UpdatePackage.VerifyExecutable(path);
        var version = FileVersionInfo.GetVersionInfo(path);
        if (new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart) != expected)
            throw new InvalidDataException("Executable version differs from release.");
    }

    private sealed class ForwardProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
