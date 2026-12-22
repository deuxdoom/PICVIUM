using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Picvium.App.Localization;
using Picvium.Core.Viewing;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private readonly Dictionary<string, OwnedImageSource> _clipboardSources = new(PathComparer);
    private readonly Dictionary<string, int> _clipboardReads = new(PathComparer);
    private string[]? _selectionPaths;
    private bool _fileOperation;
    private bool IsClipboardSource => _shownPath is not null && _clipboardSources.ContainsKey(_shownPath);
    private bool CanManageFile => !_windowClosed && !_pickerOpen && _quickSession is null && !_quickBusy && !_quickAsking && _shownPath is not null && !IsClipboardSource && !_fileOperation && _openRequest is null && _saveRequest is null && !_editorOpening;
    private IDisposable? LeaseSource(string path)
    {
        if (!_clipboardSources.TryGetValue(path, out var source)) return null;
        var lease = source.Acquire();
        _clipboardReads[path] = _clipboardReads.GetValueOrDefault(path) + 1;
        return new SourceRead(() =>
        {
            lease.Dispose();
            if (--_clipboardReads[path] == 0) _clipboardReads.Remove(path);
            ReleaseUnusedClipboardSources();
        });
    }
    private sealed class SourceRead(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
    private void ReleaseUnusedClipboardSources()
    {
        foreach (var path in _clipboardSources.Keys.Where(p => _windowClosed || (!PathComparer.Equals(p, _shownPath) && !_clipboardReads.ContainsKey(p))).ToArray())
        { _clipboardSources[path].Dispose(); _clipboardSources.Remove(path); }
    }
    private IReadOnlyList<string> Remember(IReadOnlyList<string> list, string path)
        => new[] { path }.Concat(list.Where(p => !PathComparer.Equals(p, path))).Take(12).ToArray();
    private void RememberOpened(string path)
    {
        if (_clipboardSources.ContainsKey(path)) return;
        var folder = Path.GetDirectoryName(path)!;
        _preferences = _preferences with { History = _preferences.History with
        { Files = Remember(_preferences.History.Files, path), Folders = Remember(_preferences.History.Folders, folder) } };
        _preferencesDirty = true;
    }

    private void ForgetRecentFile(string path)
    {
        var history = _preferences.History;
        if (!history.Files.Contains(path, PathComparer)) return;
        _preferences = _preferences with { History = history with { Files = history.Files.Where(p => !PathComparer.Equals(p, path)).ToArray() } };
        _preferencesDirty = true;
    }

    private void ForgetRemovedFile(string path)
    {
        _folder?.Remove(path);
        if (_selectionPaths is { } selection) _selectionPaths = selection.Where(p => !PathComparer.Equals(path, p)).ToArray();
        ForgetRecentFile(path);
    }

    private async Task RenameFileAsync()
    {
        if (!CanManageFile || _shownPath is not { } source) return;
        var name = await FileTextDialog.ShowAsync(this, L.T("files.rename"), L.T("files.name"), Path.GetFileName(source));
        if (name is null || _windowClosed || !PathComparer.Equals(source, _shownPath)) return;
        if (name is "." or ".." || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.EndsWith('.') || name.EndsWith(' ')) throw new IOException(L.T("files.invalidName"));
        var target = Path.Combine(Path.GetDirectoryName(source)!, name);
        if (StringComparer.Ordinal.Equals(source, target)) return;
        if (await ChoiceDialog.ShowAsync(this, L.T("files.rename"), L.F("files.renameConfirm", Path.GetFileName(source), name),
            [L.T("common.apply"), L.T("common.cancel")], 1, 1) != 0) return;
        if (!CanManageFile || !PathComparer.Equals(source, _shownPath)) return;
        await TransferFileAsync(source, target, move: true);
    }

    private async Task CopyMoveFileAsync(bool move)
    {
        if (!CanManageFile || _shownPath is not { } source) return;
        var title = L.T(move ? "files.move" : "files.copy");
        // The native picker supplies an existing folder; the text dialog also offers recent destinations.
        var recent = _preferences.History.Destinations;
        string? directory;
        if (recent.Count > 0)
            directory = await FileTextDialog.ShowAsync(this, title, L.T("files.destination"), recent[0], recent, folder: true);
        else
        {
            _pickerOpen = true;
            try { directory = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false })).FirstOrDefault()?.TryGetLocalPath(); }
            finally { _pickerOpen = false; }
        }
        if (directory is null || _windowClosed || !PathComparer.Equals(source, _shownPath)) return;
        directory = Path.GetFullPath(directory);
        var target = Path.Combine(directory, Path.GetFileName(source));
        if (move && await ChoiceDialog.ShowAsync(this, title, L.F("files.moveConfirm", Path.GetFileName(source), directory),
            [L.T("common.apply"), L.T("common.cancel")], 1, 1) != 0) return;
        if (!CanManageFile || !PathComparer.Equals(source, _shownPath)) return;
        await TransferFileAsync(source, target, move);
        _preferences = _preferences with { History = _preferences.History with { Destinations = Remember(recent, directory) } };
        _preferencesDirty = true;
    }

    internal async Task TransferFileAsync(string source, string target, bool move)
    {
        if (_fileOperation) return;
        _fileOperation = true; StopViewerPrefetch(); RefreshActionControls(); UpdateMetadata();
        var token = _preferencesLifetime.Token;
        try
        {
            await Task.Run(() =>
            {
                if (!Directory.Exists(Path.GetDirectoryName(target))) throw new DirectoryNotFoundException();
                if (PathComparer.Equals(source, target)) throw new IOException(L.T("files.samePath"));
                if (move) File.Move(source, target, overwrite: false);
                else
                {
                    var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".picvium-{Guid.NewGuid():N}.tmp");
                    try
                    {
                        File.Copy(source, temporary, overwrite: false);
                        token.ThrowIfCancellationRequested();
                        File.Move(temporary, target, overwrite: false);
                    }
                    finally
                    {
                        try { File.Delete(temporary); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("File copy temporary cleanup failed."); }
                    }
                }
            }, token);
            if (_windowClosed) return;
            InvalidateThumbnail(target);
            if (move)
            {
                InvalidateThumbnail(source);
                ForgetRecentFile(source);
                if (_selectionPaths is { } selection && selection.Contains(source, PathComparer))
                    _selectionPaths = selection.Select(p => PathComparer.Equals(p, source) ? target : p).ToArray();
                if (_openRequest is null && PathComparer.Equals(source, _shownPath))
                {
                    StopSlideshow();
                    if (_selectionPaths is not null) await OpenSelectionAsync(_selectionPaths, target);
                    else
                    {
                        _folder = null;
                        await ReloadCurrentAsync(target);
                    }
                }
            }
            if (!_windowClosed) ShowStatus(L.F(move ? "files.moved" : "files.copied", Path.GetFileName(target)), autoDismiss: true);
        }
        finally { _fileOperation = false; if (!_windowClosed) { RefreshActionControls(); UpdateMetadata(); } }
    }

    private async Task ShowRecentAsync(bool folders)
    {
        var paths = folders ? _preferences.History.Folders : _preferences.History.Files;
        if (paths.Count == 0) { ShowStatus(L.T("files.noRecent"), autoDismiss: true); return; }
        var path = await FileTextDialog.ShowAsync(this, L.T(folders ? "files.recentFolders" : "files.recentFiles"), L.T("files.chooseRecent"), paths[0], paths);
        if (path is null) return;
        if (folders) await OpenFolderAsync(path); else await OpenAsync(path);
    }
    private async Task CopyPathAsync()
    {
        if (_shownPath is not { } path || IsClipboardSource) return;
        var copied = await ClipboardText.TryCopyAsync(this, path);
        if (!_windowClosed) ShowStatus(L.T(copied ? "clipboard.copied" : "clipboard.failed"), autoDismiss: copied);
    }

    private void ClearRecent()
    {
        _preferences = _preferences with { History = _preferences.History with { Files = [], Folders = [], Destinations = [] } };
        _preferencesDirty = true; ShowStatus(L.T("files.cleared"), autoDismiss: true);
    }
    private async Task PasteImageAsync()
    {
        if (Clipboard is not { } clipboard) return;
        var token = _preferencesLifetime.Token;
        // Files copied in a file manager open in place, like a drop; only pixels need a temporary source.
        var files = (await clipboard.TryGetFilesAsync())?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (_windowClosed) return;
        if (files is { Length: > 0 }) { await OpenPathsAsync(files); return; }
        using var bitmap = await clipboard.TryGetBitmapAsync();
        if (_windowClosed) return;
        if (bitmap is null) { ShowStatus(L.T("files.noClipboardImage"), autoDismiss: true); return; }
        if ((long)bitmap.PixelSize.Width * bitmap.PixelSize.Height > 64L * 1024 * 1024) throw new IOException(L.T("decode.tooLarge"));
        var source = await Task.Run(() => OwnedImageSource.Create(output => bitmap.Save(output, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default), token), token);
        if (_windowClosed) { source.Dispose(); return; }
        _clipboardSources.Add(source.Path, source);
        try { await OpenAsync(source.Path); }
        finally { ReleaseUnusedClipboardSources(); }
    }

    // A dropped or pasted selection may include documents and folders. A picture without a known extension still counts.
    private static bool IsOpenable(string path, CancellationToken token)
    {
        if (ExtensionCandidates.TryGetValue(Path.GetExtension(path), out var format) && format.IsAvailable) return true;
        try { return ImageDecoder.DetectFormat(path, token) is { } detected && ImageFormats.Get(detected).IsAvailable; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal async Task OpenSelectionAsync(IEnumerable<string> paths, string? current = null)
    {
        if (!await ConfirmQuickTransitionAsync()) return;
        if (_windowClosed || _viewerSuspended) return;
        _folderRequest?.Cancel(); _openRequest?.Cancel();
        using var request = _folderRequest = CancellationTokenSource.CreateLinkedTokenSource(_preferencesLifetime.Token);
        _pendingFolderLoad = () => OpenSelectionAsync(paths, current);
        var token = request.Token;
        var settings = _preferences.Viewer;
        string[] files;
        ImageFolder? folder;
        try
        {
            files = await Task.Run(() => paths.Select(Path.GetFullPath).Distinct(PathComparer).Where(path =>
            {
                token.ThrowIfCancellationRequested();
                return File.Exists(path) && (current is not null || IsOpenable(path, token));
            }).ToArray(), token);
            if (_windowClosed || token.IsCancellationRequested) return;
            if (files.Length == 0)
            {
                if (current is not null) ShowEmpty();
                else ShowStatus(L.T("status.noOpenable"), autoDismiss: true);
                return;
            }
            var selected = current is not null && files.Contains(current, PathComparer) ? current : files[0];
            folder = files.Length == 1 && current is null ? null
                : await Task.Run(() => OrderedFolder(Path.GetDirectoryName(selected)!, files, selected, settings, token), token);
            if (_windowClosed || token.IsCancellationRequested) return;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        finally { if (_folderRequest == request) { _folderRequest = null; _pendingFolderLoad = null; } }
        if (folder is null) { await OpenAsync(files[0]); return; }
        _browsingFolder = false; StopSlideshow(); StopWatchingFolder();
        _selectionPaths = files;
        _folder = folder;
        if (PathComparer.Equals(folder.Current, current)) await ReloadCurrentAsync(folder.Current);
        else await LoadAsync(folder.Current, null, navigating: true);
    }
    private void StopWatchingFolder()
    {
        _watchRefreshRequest?.Cancel();
        _watchGeneration++; _watcher?.Dispose(); _watcher = null; _watchedFolder = null; _watchDirty = false; _watchPixelPaths.Clear(); _watchAllPixels = false; _watchTimer.Stop();
    }
}
