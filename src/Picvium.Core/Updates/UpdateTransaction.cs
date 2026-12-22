using System.Security.Cryptography;
using System.Text.Json;

namespace Picvium.Core.Updates;

public sealed record UpdateJournalFile(string Path, PackageFile? Previous, PackageFile? Next, bool Started = false);
public sealed record UpdateJournal(string State, IReadOnlyList<UpdateJournalFile> Files, string? Error = null);

/// <summary>File transaction. A platform host waits for the old process and confirms the new one has opened.</summary>
public static class UpdateTransaction
{
    public static async Task ApplyAsync(UpdatePlan plan, Func<Task> startAndConfirm, Action<string, string>? progress = null)
    {
        plan.Validate();
        if (plan.Release.PackageKind != UpdatePackageKind.Portable) throw new InvalidDataException("Installer packages cannot enter a portable transaction.");
        using var updateLock = new FileStream(UpdatePackage.Inside(plan.Root, ".picvium-update/install.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        if (File.Exists(plan.JournalFile)) throw new IOException("An update journal already exists; recover it first.");
        if (!File.Exists(plan.ConsentFile) || File.ReadAllText(plan.ConsentFile) != plan.Nonce) throw new IOException("App exit was not approved.");
        var token = CancellationToken.None; // Once replacement starts, cancellation must not interrupt rollback.
        var manifest = ReadManifest(plan.Staged, plan.Release.Version);
        UpdatePackage.VerifyDirectory(plan.Staged, manifest, token);
        // Rehash the signed package too. Never install staged bytes based only on a mutable plan/manifest.
        using (var archive = File.OpenRead(plan.Package))
            if (archive.Length != plan.Release.Asset!.Size || !Hash(archive).Equals(plan.Release.Asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Downloaded package changed before installation.");
        // Re-extraction anchors the staged manifest and all files to the downloaded ZIP.
        var checkedPath = UpdatePackage.Inside(plan.Workspace, "checked");
        var checkedManifest = UpdatePackage.Extract(plan.Package, checkedPath, plan.Release, token);
        try
        {
            if (!ManifestEquals(manifest, checkedManifest)) throw new InvalidDataException("Staged manifest changed.");
        }
        finally { Directory.Delete(checkedPath, true); }
        var previous = ReadManifest(plan.Root, UpdateRelease.ParseVersion(plan.CurrentVersion), allowLegacyLanguageFiles: true);
        UpdatePackage.VerifyDirectory(plan.Root, previous, token);
        var oldFiles = previous.Files.Append(Describe(plan.Root, UpdatePackage.ManifestPath)).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var newFiles = manifest.Files.Append(Describe(plan.Staged, UpdatePackage.ManifestPath)).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var paths = oldFiles.Keys.Union(newFiles.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        var entries = paths.Select(path => new UpdateJournalFile(path, oldFiles.GetValueOrDefault(path), newFiles.GetValueOrDefault(path))).ToArray();
        // Reject new-package collisions with files the installed package does not own.
        foreach (var entry in entries)
        {
            var target = UpdatePackage.Inside(plan.Root, entry.Path);
            if (Directory.Exists(target) || entry.Previous is null && File.Exists(target)) throw new IOException("An unowned file blocks the update.");
        }
        if (Directory.Exists(plan.Backup)) throw new IOException("Backup already exists.");
        Directory.CreateDirectory(plan.Backup);
        var journal = new UpdateJournal("applying", entries);
        WriteJournal(plan, journal);
        var confirmed = false;
        try
        {
            for (var index = 0; index < entries.Length; index++)
            {
                var entry = entries[index] = entries[index] with { Started = true };
                WriteJournal(plan, journal);
                var target = UpdatePackage.Inside(plan.Root, entry.Path);
                if (entry.Previous is not null)
                {
                    var backup = UpdatePackage.Inside(plan.Backup, entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Move(target, backup);
                }
                if (entry.Next is not null)
                {
                    // Copy beside the backup first: a failed copy never leaves a partial destination file.
                    var incoming = UpdatePackage.Inside(plan.Workspace, "incoming/" + entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(incoming)!);
                    File.Copy(UpdatePackage.Inside(plan.Staged, entry.Next.Path), incoming, false);
                    VerifyFile(incoming, entry.Next);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(incoming, target);
                }
                progress?.Invoke("installed", entry.Path);
            }
            UpdatePackage.VerifyDirectory(plan.Root, manifest, token);
            WriteJournal(plan, journal with { State = "starting" });
            await startAndConfirm().ConfigureAwait(false);
            confirmed = true;
            WriteJournal(plan, journal with { State = "complete" });
        }
        catch (Exception failure)
        {
            // A running, confirmed new app owns its loaded files. A final journal write failure retains the backup.
            if (confirmed) throw new IOException("The new app started; the backup was retained because the final journal could not be saved.", failure);
            try { Recover(plan, failure.Message); }
            catch (Exception recovery) { throw new IOException($"Update recovery required. Backup: {plan.Backup}", new AggregateException(failure, recovery)); }
            throw new IOException("Update failed; the previous version was restored.", failure);
        }
    }

    public static void Recover(UpdatePlan plan, string? error = null)
    {
        plan.Validate();
        var journal = ReadJournal(plan);
        if (journal.State is "complete" or "rolledBack") return;
        foreach (var entry in journal.Files.Reverse().Where(f => f.Started))
        {
            var target = UpdatePackage.Inside(plan.Root, entry.Path);
            var backup = UpdatePackage.Inside(plan.Backup, entry.Path);
            if (entry.Previous is { } old)
            {
                if (!File.Exists(backup)) { VerifyFile(target, old); continue; } // Already restored, or not yet moved.
                VerifyFile(backup, old);
                if (File.Exists(target))
                {
                    if (entry.Next is null) throw new IOException("An unexpected file blocks recovery.");
                    VerifyFile(target, entry.Next); // Do not delete a file written by somebody else.
                    File.Delete(target);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(backup, target);
            }
            else if (File.Exists(target))
            {
                VerifyFile(target, entry.Next!);
                File.Delete(target);
            }
        }
        WriteJournal(plan, journal with { State = "rolledBack", Error = error ?? journal.Error });
    }

    public static UpdateJournal ReadJournal(UpdatePlan plan)
    {
        UpdatePackage.RejectLinks(plan.JournalFile);
        if (new FileInfo(plan.JournalFile).Length > 2 * 1024 * 1024) throw new InvalidDataException("Update journal is too large.");
        using var input = File.OpenRead(plan.JournalFile);
        var journal = JsonSerializer.Deserialize<UpdateJournal>(input, UpdatePackage.JsonOptions) ?? throw new InvalidDataException("Empty update journal.");
        if (journal.Files is null || journal.Files.Count > UpdatePackage.MaximumEntries * 2 || journal.State is not ("applying" or "starting" or "complete" or "rolledBack"))
            throw new InvalidDataException("Invalid update journal.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in journal.Files)
        {
            if (file is null || !UpdatePackage.IsOwnedPath(file.Path) || !paths.Add(file.Path) || file.Previous is null && file.Next is null)
                throw new InvalidDataException("Invalid journal path.");
            foreach (var info in new[] { file.Previous, file.Next }.OfType<PackageFile>())
                if (!info.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase) || !UpdatePackage.IsOwnedPath(info.Path)
                    || info.Size < 0 || info.Size > UpdatePackage.MaximumExtracted || !UpdateRelease.IsHash(info.Sha256))
                    throw new InvalidDataException("Invalid journal file.");
        }
        return journal;
    }

    private static bool ManifestEquals(PackageManifest left, PackageManifest right)
        => left.SchemaVersion == right.SchemaVersion && left.Version == right.Version && left.Files.SequenceEqual(right.Files);
    private static PackageManifest ReadManifest(string root, Version version, bool allowLegacyLanguageFiles = false)
    { using var input = File.OpenRead(UpdatePackage.Inside(root, UpdatePackage.ManifestPath)); return UpdatePackage.ReadManifest(input, version, allowLegacyLanguageFiles); }
    private static PackageFile Describe(string root, string path)
    { using var file = File.OpenRead(UpdatePackage.Inside(root, path)); return new(path, file.Length, Hash(file)); }
    private static string Hash(Stream input) => Convert.ToHexString(SHA256.HashData(input));
    private static void VerifyFile(string path, PackageFile file)
    {
        using var input = File.OpenRead(path);
        if (input.Length != file.Size || !Hash(input).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("File changed during update or recovery.");
    }
    private static void WriteJournal(UpdatePlan plan, UpdateJournal journal)
    {
        var temporary = UpdatePackage.Inside(plan.Workspace, "journal.next.json");
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(output, journal, UpdatePackage.JsonOptions); output.Flush(true); }
        File.Move(temporary, plan.JournalFile, true);
    }
}
