using System.Security.Cryptography;
using System.Text.Json;

namespace Picvium.Core.Settings;

/// <summary>Bounded, versioned settings IO on a worker. Atomic commit and optimistic external-edit protection.</summary>
public sealed class SettingsStore : IDisposable
{
    private readonly SemaphoreSlim _serial = new(1);
    private byte[]? _expectedHash;
    private bool _loaded, _canSave;
    private readonly IRuntimePaths _paths;
    public string FilePath { get; }
    public SettingsStore(IRuntimePaths paths)
    {
        _paths = paths;
        FilePath = Path.Combine(Path.GetFullPath(paths.SettingsDirectory), "settings.ini");
    }
    public void Dispose() => _serial.Dispose();

    public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => Load(cancellationToken), cancellationToken).ConfigureAwait(false); }
        finally { _serial.Release(); }
    }

    private SettingsLoadResult Load(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var issues = new List<SettingsIssue>();
        _expectedHash = null; _canSave = false; _loaded = true;
        try
        {
            if (!File.Exists(FilePath))
            {
                if (TryBackup(issues, token) is { } backup) return Result(backup, SettingsLoadState.RecoveredBackup, true, issues);
                return Result(new(), SettingsLoadState.Missing, true, issues);
            }
            var bytes = ReadBounded(FilePath, token);
            _expectedHash = SHA256.HashData(bytes);
            try
            {
                var (root, version) = SettingsJson.Parse(bytes);
                if (version > PicviumSettings.CurrentVersion)
                {
                    issues.Add(new("schemaVersion", "Newer settings version; file will not be overwritten."));
                    return Result(new(), SettingsLoadState.FutureVersion, false, issues);
                }
                if (version < PicviumSettings.CurrentVersion)
                {
                    root = SettingsJson.Migrate(root, version);
                }
                var settings = SettingsJson.Normalize(root, issues);
                if (version < PicviumSettings.CurrentVersion)
                {
                    // Commit a successful migration now, even if the user changes no preferences this session.
                    // Save rechecks the original hash under its cross-process lock before committing.
                    _canSave = true;
                    try { Save(settings, token); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                    {
                        // A persistence failure does not turn a valid old settings file into corrupt/default settings.
                        issues.Add(new("migrationSave", "Migrated settings could not be saved; the original is preserved: " + ex.Message));
                    }
                }
                return Result(settings, version < PicviumSettings.CurrentVersion ? SettingsLoadState.Migrated : SettingsLoadState.Loaded, true, issues);
            }
            catch (JsonException ex)
            {
                // Keep the damaged original in place; do not create a quarantine or overwrite user data.
                issues.Add(new("file", "Corrupt settings preserved in place; settings are read-only: " + ex.Message));
                if (TryBackup(issues, token) is { } backup) return Result(backup, SettingsLoadState.RecoveredBackup, false, issues);
                return Result(new(), SettingsLoadState.Unavailable, false, issues);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            issues.Add(new("file", "Settings unavailable; read-only defaults: " + ex.Message));
            return Result(new(), SettingsLoadState.Unavailable, false, issues);
        }
    }

    private SettingsLoadResult Result(PicviumSettings settings, SettingsLoadState state, bool canSave, List<SettingsIssue> issues)
    {
        _canSave = canSave;
        return new(settings, state, canSave, issues.AsReadOnly());
    }

    private PicviumSettings? TryBackup(List<SettingsIssue> issues, CancellationToken token)
    {
        if (!File.Exists(FilePath + ".bak")) return null;
        try
        {
            var (root, version) = SettingsJson.Parse(ReadBounded(FilePath + ".bak", token));
            if (version > PicviumSettings.CurrentVersion) return null;
            return SettingsJson.Normalize(SettingsJson.Migrate(root, version), issues);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            issues.Add(new("backup", "Backup unavailable: " + ex.Message));
            return null;
        }
    }

    public async Task SaveAsync(PicviumSettings settings, CancellationToken cancellationToken = default)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await Task.Run(() => Save(settings, cancellationToken), cancellationToken).ConfigureAwait(false); }
        finally { _serial.Release(); }
    }

    private void Save(PicviumSettings settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_loaded || !_canSave) throw new InvalidOperationException("Load writable settings before saving.");
        if (settings.SchemaVersion != PicviumSettings.CurrentVersion || settings.Export.JpegQuality is < 1 or > 100
            || settings.Export.WebpQuality is < 1 or > 100 || settings.Export.AvifQuality is < 1 or > 100)
            throw new ArgumentException("Invalid settings version or export quality.", nameof(settings));
        if (settings.Toolbar.CommandIds.Count > Commands.ToolbarLayout.MaximumItems || settings.Toolbar.CommandIds.Any(id => !Commands.ToolbarLayout.IsValidId(id)))
            throw new ArgumentException("Invalid toolbar command IDs.", nameof(settings));
        if (settings.Shortcuts.Count > SettingsJson.MaximumShortcuts || settings.Shortcuts.Any(x => !SettingsJson.ValidShortcut(x.Key, x.Value)))
            throw new ArgumentException("Invalid keyboard shortcuts.", nameof(settings));
        if (settings.Window.NormalBounds is { } bounds && !Viewing.WindowPlacement.IsValid(bounds))
            throw new ArgumentException("Invalid window geometry.", nameof(settings));
        var snapshot = settings with { LastSavedUtc = DateTimeOffset.UtcNow };
        var bytes = SettingsJson.Serialize(snapshot);
        _ = SettingsJson.Parse(bytes); // also rejects duplicate extension keys and oversized snapshots
        _paths.EnsureSettingsDirectory();
        using var writeLock = SettingsWriteLock.Acquire(FilePath);
        EnsureUnchanged(token);
        var temporary = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       bufferSize: 4096, FileOptions.WriteThrough))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(FilePath)) File.Replace(temporary, FilePath, destinationBackupFileName: null);
            else File.Move(temporary, FilePath, overwrite: false);
            _expectedHash = SHA256.HashData(bytes);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning($"Settings temporary file cleanup: {ex.GetType().Name}"); }
        }
    }

    private void EnsureUnchanged(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = File.Exists(FilePath) ? SHA256.HashData(ReadBounded(FilePath, token)) : null;
        if ((_expectedHash is null) != (current is null) || _expectedHash is not null && !current!.AsSpan().SequenceEqual(_expectedHash))
            throw new IOException("Settings were changed by another process; reload before saving.");
    }

    private static byte[] ReadBounded(string path, CancellationToken token)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > SettingsJson.MaximumBytes) throw new JsonException("Settings exceed the one MiB limit.");
        var bytes = new byte[checked((int)input.Length)];
        token.ThrowIfCancellationRequested();
        input.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return bytes;
    }
}
