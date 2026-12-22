using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Picvium.Core.Updates;

namespace Picvium.App.Platform;

/// <summary>Reuses release/download/exit consent, but delegates installed-file ownership to Inno, never the ZIP transaction.</summary>
internal static class InstalledUpdateHost
{
    internal sealed record Result(string State, int? ExitCode);

    internal static async Task<UpdatePlan> PrepareAsync(string root, UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        var workspace = UpdatePackage.Inside(UpdatePlan.InstalledWorkspaceParent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            using var parent = Process.GetCurrentProcess();
            var plan = new UpdatePlan(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), workspace,
                WindowsUpdateHost.CurrentVersion.ToString(3), release with { Notes = "" }, Environment.ProcessId,
                parent.StartTime.ToUniversalTime().Ticks, Guid.NewGuid().ToString("N"));
            plan.Validate();
            using var client = new UpdateClient();
            await client.DownloadAsync(release, plan.Package, new DownloadProgress(progress), token).ConfigureAwait(false);
            progress?.Report(new(release.Asset!.Size, true));
            VerifyInstaller(plan);
            await Task.Run(() => CopyHelper(plan, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            plan.Save();
            return plan;
        }
        catch { UpdatePackage.RejectLinks(workspace); Directory.Delete(workspace, true); throw; }
    }

    internal static void CopyHelper(UpdatePlan plan, CancellationToken token)
    {
        plan.Validate();
        using var input = File.OpenRead(UpdatePackage.Inside(plan.Root, UpdatePackage.ManifestPath));
        var manifest = UpdatePackage.ReadManifest(input, UpdateRelease.ParseVersion(plan.CurrentVersion));
        // The single-file managed helper needs its host runtime, not codecs, fonts, models or user settings.
        foreach (var file in manifest.Files.Where(f => f.Path == "Picvium.exe" || f.Path.StartsWith("lib/dotnet/", StringComparison.Ordinal)))
        {
            token.ThrowIfCancellationRequested();
            var source = UpdatePackage.Inside(plan.Root, file.Path);
            var target = UpdatePackage.Inside(plan.Staged, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var read = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var write = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072]; int count; long bytes = 0;
            while ((count = read.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                bytes += count; hash.AppendData(buffer, 0, count); write.Write(buffer, 0, count);
            }
            if (bytes != file.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The installed helper differs from its manifest.");
        }
        WindowsUpdateHost.CheckVersion(Path.Combine(plan.Staged, "Picvium.exe"), UpdateRelease.ParseVersion(plan.CurrentVersion));
    }

    internal static void VerifyInstaller(UpdatePlan plan)
    {
        plan.Validate();
        UpdatePackage.RejectLinks(plan.Package);
        using var input = new FileStream(plan.Package, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length != plan.Release.Asset!.Size || !Convert.ToHexString(SHA256.HashData(input)).Equals(plan.Release.Asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installer size or SHA-256 mismatch.");
        var version = FileVersionInfo.GetVersionInfo(plan.Package);
        if (new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart) != plan.Release.Version)
            throw new InvalidDataException("Installer version differs from the release.");
    }

    internal static ProcessStartInfo InstallerStart(UpdatePlan plan)
    {
        var start = new ProcessStartInfo(plan.Package) { UseShellExecute = true, WorkingDirectory = plan.Workspace };
        // The shell lets Setup request elevation for Program Files.
        // The ordinary upgrade wizard remains visible. Setup offers no forced process close or restart.
        start.ArgumentList.Add("/DIR=" + plan.Root);
        start.ArgumentList.Add("/NORESTART");
        start.ArgumentList.Add("/RESTARTEXITCODE=3010");
        start.ArgumentList.Add("/LOG=" + Path.Combine(plan.Workspace, "setup.log"));
        return start;
    }

    // Platform host has verified its copied executable and waited for actual parent exit + nonce consent.
    // The two delegates let isolated integration tests execute the real Setup without presenting a blocking wizard.
    internal static async Task<int> ApplyAsync(UpdatePlan plan, Func<ProcessStartInfo, Process?>? launch = null, Func<bool, Task>? restart = null)
    {
        try
        {
            plan.Validate();
            if (plan.Release.PackageKind != UpdatePackageKind.Installed || !File.Exists(plan.ConsentFile) || File.ReadAllText(plan.ConsentFile) != plan.Nonce)
                throw new IOException("Installed update exit was not approved.");
            VerifyInstaller(plan);
            RequireOriginalInstallation(plan);
            // Keep the checked file open against writes/deletion throughout process creation and installation.
            using var packageLock = new FileStream(plan.Package, FileMode.Open, FileAccess.Read, FileShare.Read);
            VerifyInstaller(plan);
            WriteResult(plan, new("installing", null));
            using var installer = (launch ?? Process.Start)(InstallerStart(plan)) ?? throw new IOException("Could not start the installer.");
            await installer.WaitForExitAsync().ConfigureAwait(false);
            var result = ClassifyExit(installer.ExitCode);
            if (result.State == "complete") VerifyInstalledResult(plan);
            WriteResult(plan, result);
            if (result.State == "complete")
                await (restart?.Invoke(true) ?? WindowsUpdateHost.StartAndConfirmAsync(plan)).ConfigureAwait(false);
            else if (result.State is "cancelled" or "failed")
            {
                // Setup can cancel before or during copying. Restart only a fully verified original package.
                RequireOriginalInstallation(plan); VerifyDirectory(plan.Root, UpdateRelease.ParseVersion(plan.CurrentVersion));
                if (restart is not null) await restart(false).ConfigureAwait(false);
                else WindowsUpdateHost.StartTarget(plan, false).Dispose();
            }
            return result.State == "complete" ? 0 : result.ExitCode ?? 1;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Installed update: {ex}");
            try
            {
                File.WriteAllText(Path.Combine(plan.Workspace, "error.txt"), ex.ToString());
                WriteResult(plan, ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } ? new("cancelled", 2) : new("failed", null));
                // A failed/cancelled install may leave mixed files. Retain the installer/logs for manual recovery.
                // Do not label this an automatic rollback or start a partially installed application.
                if (File.Exists(plan.ConsentFile) && File.ReadAllText(plan.ConsentFile) == plan.Nonce)
                {
                    RequireOriginalInstallation(plan);
                    VerifyDirectory(plan.Root, UpdateRelease.ParseVersion(plan.CurrentVersion));
                    if (restart is not null) await restart(false).ConfigureAwait(false);
                    else WindowsUpdateHost.StartTarget(plan, false).Dispose();
                }
            }
            catch (Exception report) when (report is IOException or UnauthorizedAccessException) { Trace.TraceError($"Installed update report: {report}"); }
            return ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } ? 2 : 1;
        }
    }

    internal static Result ClassifyExit(int code) => new(code switch
    { 0 => "complete", 2 or 5 => "cancelled", 3010 => "rebootRequired", _ => "failed" }, code);

    private static void RequireOriginalInstallation(UpdatePlan plan)
    {
        if (!WindowsInstallation.IsInstalled(Path.Combine(plan.Root, "Picvium.exe"))) throw new IOException("The registered installation changed.");
        WindowsUpdateHost.CheckVersion(Path.Combine(plan.Root, "Picvium.exe"), UpdateRelease.ParseVersion(plan.CurrentVersion));
    }

    internal static void VerifyInstalledResult(UpdatePlan plan)
    {
        if (!WindowsInstallation.IsInstalled(Path.Combine(plan.Root, "Picvium.exe"))) throw new IOException("The installer did not register this application.");
        WindowsUpdateHost.CheckVersion(Path.Combine(plan.Root, "Picvium.exe"), plan.Release.Version);
        VerifyDirectory(plan.Root, plan.Release.Version);
    }

    private static void VerifyDirectory(string root, Version version)
    {
        using var input = File.OpenRead(UpdatePackage.Inside(root, UpdatePackage.ManifestPath));
        var manifest = UpdatePackage.ReadManifest(input, version);
        UpdatePackage.VerifyDirectory(root, manifest, CancellationToken.None);
    }

    internal static void WriteResult(UpdatePlan plan, Result result)
    {
        var temporary = Path.Combine(plan.Workspace, "result.pending");
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(output, result, UpdatePackage.JsonOptions); output.Flush(true); }
        File.Move(temporary, plan.JournalFile, true);
    }

    internal static string FinishStartup(UpdatePlan plan)
    {
        if (!File.Exists(plan.JournalFile)) return "recovery";
        if (new FileInfo(plan.JournalFile).Length > 4096) throw new InvalidDataException("Invalid installer result.");
        var result = JsonSerializer.Deserialize<Result>(File.ReadAllBytes(plan.JournalFile), UpdatePackage.JsonOptions)
            ?? throw new InvalidDataException("Missing installer result.");
        // Only confirmed completion can discard logs/helper; cancelled/failed/reboot cases retain recovery evidence.
        if (result.State == "complete" && WindowsUpdateHost.CurrentVersion == plan.Release.Version)
        {
            UpdatePackage.RejectLinks(plan.Workspace);
            try { Directory.Delete(plan.Workspace, true); } catch (IOException) { }
            return "complete";
        }
        return result.State is "cancelled" or "rebootRequired" ? result.State : "recovery";
    }

    private sealed class DownloadProgress(IProgress<UpdateProgress>? progress) : IProgress<long>
    { public void Report(long value) => progress?.Report(new(value, false)); }
}
