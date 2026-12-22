using Avalonia.Threading;

namespace Picvium.App;

public partial class MainWindow
{
    private FileSystemWatcher? _watcher;
    private string? _watchedFolder;
    private int _watchGeneration;
    private bool _watchDirty, _watchRefreshing;
    private CancellationTokenSource? _watchRefreshRequest;
    private readonly HashSet<string> _watchPixelPaths = new(PathComparer);
    private bool _watchAllPixels;
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };

    private void InitializeFolderWatcher()
    {
        _watchTimer.Tick += async (_, _) => await RefreshWatchedFolderAsync();
        Closed += (_, _) => { _watchGeneration++; _watchTimer.Stop(); _watcher?.Dispose(); _watcher = null; };
    }

    private async void WatchFolder(string directory)
    {
        if (_windowClosed || PathComparer.Equals(directory, _watchedFolder)) return;
        var generation = ++_watchGeneration;
        _watchRefreshRequest?.Cancel();
        _watcher?.Dispose(); _watcher = null;
        _watchedFolder = directory; _watchDirty = false; _watchPixelPaths.Clear(); _watchAllPixels = false;
        try
        {
            var watcher = await Task.Run(() => new FileSystemWatcher(directory)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
            });
            if (_windowClosed || generation != _watchGeneration) { watcher.Dispose(); return; }
            _watcher = watcher;
            // One queued UI callback per burst. FileSystemWatcher can report a
            // create, several writes and a rename for every file in a large copy.
            var pending = new Dictionary<string, bool>(PathComparer);
            var posted = false;
            var overflow = false;
            void Changed(string? path, bool pixels = true)
            {
                lock (pending)
                {
                    if (path is null || pending.Count >= 2048) { overflow = true; pending.Clear(); }
                    else if (!overflow) pending[path] = pixels || pending.GetValueOrDefault(path);
                    if (posted) return;
                    posted = true;
                }
                Dispatcher.UIThread.Post(Flush, DispatcherPriority.Background);
            }
            void Flush()
            {
                if (_windowClosed || generation != _watchGeneration) return;
                KeyValuePair<string, bool>[] batch;
                bool all;
                lock (pending)
                {
                    batch = pending.ToArray(); pending.Clear();
                    all = overflow; overflow = false; posted = false;
                }
                var relevant = all;
                if (all)
                {
                    StopViewerPrefetch(clearCache: true); _thumbnailCache.Clear();
                    _watchAllPixels = true; _watchPixelPaths.Clear();
                }
                foreach (var (path, pixels) in batch)
                {
                    if (!ExtensionCandidates.ContainsKey(Path.GetExtension(path)) && !PathComparer.Equals(path, _shownPath)) continue;
                    relevant = true;
                    InvalidateThumbnail(path);
                    if (_watchPixelPaths.Count >= 2048) { _watchAllPixels = true; _watchPixelPaths.Clear(); }
                    else if (pixels && !_watchAllPixels) _watchPixelPaths.Add(path);
                }
                if (!relevant) return;
                _watchDirty = true;
                if (_viewerSuspended) return;
                _watchTimer.Stop(); _watchTimer.Start();
            }
            watcher.Created += (_, e) => Changed(e.FullPath);
            watcher.Deleted += (_, e) => Changed(e.FullPath, false);
            watcher.Changed += (_, e) => Changed(e.FullPath);
            watcher.Renamed += (_, e) => { Changed(e.OldFullPath, false); Changed(e.FullPath); };
            watcher.Error += (_, _) => Changed(null);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { System.Diagnostics.Trace.TraceWarning($"Folder watcher: {ex.GetType().Name}"); }
    }

    private bool DeferWatcherRefresh => _editorOpening || _quickSession is not null || _quickBusy || _quickAsking
        || _fileOperation || _openRequest is not null || _folderRequest is not null || _saveRequest is not null
        || _pickerOpen || _preferencesClosing || OwnedWindows.Any();

    private async Task RefreshWatchedFolderAsync()
    {
        if (_watchRefreshing) return;
        if (_windowClosed || _viewerSuspended || !_watchDirty) { _watchTimer.Stop(); return; }
        if (DeferWatcherRefresh) return;
        if (_watchedFolder is not { } directory) return;
        _watchRefreshing = true; _watchDirty = false;
        var generation = _watchGeneration;
        using var request = _watchRefreshRequest = CancellationTokenSource.CreateLinkedTokenSource(_preferencesLifetime.Token);
        var token = request.Token;
        var current = _shownPath; var index = _folder?.Index ?? 0; var settings = _preferences.Viewer;
        var changed = _watchPixelPaths.ToArray(); _watchPixelPaths.Clear();
        var reloadCurrent = _watchAllPixels || (current is not null && changed.Contains(current, PathComparer)); _watchAllPixels = false;
        try
        {
            var folder = await Task.Run(() =>
            {
                var files = OpenableFiles(directory, token);
                // "All files" also accepts images with a non-standard extension. An
                // unrelated change in this folder must not evict such a file.
                var selected = current is not null && (files.Contains(current, PathComparer) || File.Exists(current)) ? current : null;
                if (files.Count == 0 && selected is null) return null;
                var result = OrderedFolder(directory, files, selected, settings, token);
                if (selected is null) result.Select(result.Paths[Math.Clamp(index, 0, result.Count - 1)]);
                return result;
            }, token);
            if (_windowClosed || token.IsCancellationRequested || generation != _watchGeneration) return;
            // The user may have navigated, changed order, opened a modal or begun a
            // save while the worker was reading dates. Re-list once that has settled.
            if (DeferWatcherRefresh || !PathComparer.Equals(_shownPath, current) || settings != _preferences.Viewer)
            {
                _watchDirty = true;
                if (reloadCurrent && current is not null) _watchPixelPaths.Add(current);
                return;
            }
            _folder = folder;
            if (folder is null) ShowEmpty();
            else if (!PathComparer.Equals(folder.Current, current)) await LoadAsync(folder.Current, null, navigating: true);
            else if (reloadCurrent) await ReloadCurrentAsync(current!);
            UpdateNavigation(); ScheduleViewerPrefetch();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.TraceWarning($"Folder refresh: {ex.GetType().Name}"); }
        finally { _watchRefreshRequest = null; _watchRefreshing = false; if (!_watchDirty) _watchTimer.Stop(); }
    }
}
