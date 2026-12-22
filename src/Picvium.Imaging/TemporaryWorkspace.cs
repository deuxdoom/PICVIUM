using System.Diagnostics;
using System.Text;

namespace Picvium.Imaging;

/// <summary>A private scratch directory whose lease stays open for the entire operation.</summary>
internal sealed class TemporaryWorkspace : IDisposable
{
    internal const string LeaseName = ".picvium-workspace";
    internal const string LeaseContents = "PICVIUM-WORKSPACE-v1";
    private FileStream? _lease;
    internal string DirectoryPath { get; }

    private TemporaryWorkspace(string directory, FileStream lease) { DirectoryPath = directory; _lease = lease; }
    internal static string Root => Path.Combine(Path.GetTempPath(), "Picvium");
    internal static TemporaryWorkspace CreateEditor() => Create(Root, "editor-");
    internal static TemporaryWorkspace CreateUpscale() => Create(Path.Combine(Root, "upscale"), "");

    internal static TemporaryWorkspace Create(string parent, string prefix)
    {
        var directory = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        FileStream? lease = null;
        try
        {
            lease = new FileStream(Path.Combine(directory, LeaseName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            lease.Write(Encoding.ASCII.GetBytes(LeaseContents));
            lease.Flush(flushToDisk: true);
            return new(directory, lease);
        }
        catch
        {
            lease?.Dispose();
            TryDelete(directory);
            throw;
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _lease, null)?.Dispose();
        TryDelete(DirectoryPath);
    }

    // Reparse points are never followed, including links placed inside an otherwise owned directory.
    internal static bool HasLinks(string directory)
    {
        var pending = new Stack<string>(); pending.Push(directory);
        while (pending.TryPop(out var path))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
            if ((attributes & FileAttributes.Directory) != 0)
                foreach (var child in Directory.EnumerateFileSystemEntries(path)) pending.Push(child);
        }
        return false;
    }

    private static bool HasLinkedAncestor(string path)
    {
        for (DirectoryInfo? current = new(path); current is not null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        return false;
    }

    internal static bool TryDelete(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return false;
            if (HasLinkedAncestor(directory) || HasLinks(directory)) return false;
            // Keep ownership evidence until every snapshot/output has gone. A failed deletion must
            // not turn a large abandoned workspace into an unmarked legacy folder on the next launch.
            foreach (var child in Directory.EnumerateFileSystemEntries(directory))
            {
                if (Path.GetFileName(child) == LeaseName) continue;
                if (Directory.Exists(child)) Directory.Delete(child, recursive: true);
                else File.Delete(child);
            }
            File.Delete(Path.Combine(directory, LeaseName));
            Directory.Delete(directory, recursive: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>Reclaims only old, marked, unlocked app workspaces. Legacy unmarked folders remain untouched.</summary>
public static class TemporaryWorkspaceMaintenance
{
    public static Task CleanupStaleAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => Cleanup(TemporaryWorkspace.Root, DateTime.UtcNow, cancellationToken), cancellationToken);

    internal static int Cleanup(string root, DateTime nowUtc, CancellationToken token = default)
    {
        var deleted = 0;
        try
        {
            for (DirectoryInfo? ancestor = new(root); ancestor is not null; ancestor = ancestor.Parent)
                if (ancestor.Exists && (ancestor.Attributes & FileAttributes.ReparsePoint) != 0) return 0;
            foreach (var (parent, prefix) in new[] { (root, "editor-"), (Path.Combine(root, "upscale"), "") })
            {
                if (!Directory.Exists(parent) || (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var directory in Directory.EnumerateDirectories(parent))
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(directory);
                    if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _)) continue;
                    try
                    {
                        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0
                            || nowUtc - Directory.GetLastWriteTimeUtc(directory) <= TimeSpan.FromDays(1)) continue;
                        var marker = Path.Combine(directory, TemporaryWorkspace.LeaseName);
                        if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0) continue;
                        using (var lease = new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        {
                            if (lease.Length != TemporaryWorkspace.LeaseContents.Length) continue;
                            var bytes = new byte[TemporaryWorkspace.LeaseContents.Length];
                            lease.ReadExactly(bytes);
                            if (!bytes.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(TemporaryWorkspace.LeaseContents))) continue;
                            if (TemporaryWorkspace.HasLinks(directory)) continue;
                        }
                        // Names are unique and never reused; a new operation cannot take over this expired folder.
                        if (TemporaryWorkspace.TryDelete(directory)) deleted++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* active or unavailable */ }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Trace.TraceWarning($"Temporary workspace cleanup: {ex.GetType().Name}"); }
        if (deleted > 0) Trace.TraceInformation($"Removed {deleted} expired temporary workspaces.");
        return deleted;
    }
}
