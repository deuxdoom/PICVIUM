using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Picvium.Core.Viewing;
using Picvium.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

// Folder navigation (T1-02, D-038): the openable images next to the shown file, in natural file-name order,
// through the Go menu, the toolbar arrows and Left/Right, Backspace/Space, Home/End. Also opens folders,
// dropped files and the start-up argument.
public partial class MainWindow
{
    // Keep the registry cheap at startup. Capability probing belongs on the
    // listing worker, and only for extensions actually encountered in the folder.
    private static readonly Dictionary<string, ImageFormatInfo> ExtensionCandidates = Enum.GetValues<ImageFileFormat>()
        .Select(ImageFormats.Get)
        .SelectMany(format => format.Extensions.Select(extension => (extension, format)))
        .ToDictionary(entry => "." + entry.extension, entry => entry.format, StringComparer.OrdinalIgnoreCase);
    // Windows and macOS file systems are case-insensitive by default; Linux file systems usually are not.
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private ImageFolder? _folder;
    private CancellationTokenSource? _folderRequest;
    private readonly TaskCompletionSource _shownReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _externalSequence = Task.CompletedTask;
    private int _externalRequest;
    private bool _externalClosed;

    private void InitializeNavigation()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        // Service initial paint, input and an already queued close before starting
        // the first external decode. No timer or extra delay on subsequent opens.
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!_viewerSuspended && !_externalClosed) _shownReady.TrySetResult();
        }, DispatcherPriority.Background);
        Closed += (_, _) => { _externalClosed = true; _shownReady.TrySetCanceled(); _folderRequest?.Cancel(); };
    }

    /// <summary>Opens <paramref name="path"/> (a file or a folder) once the window is shown, e.g. from the command line.</summary>
    public void OpenWhenShown(string path) => _ = OpenExternalAsync(path);

    /// <summary>Same path for initial arguments and a later file-manager request; UI-context owned.</summary>
    internal Task OpenExternalAsync(string? path)
    {
        if (_externalClosed) return Task.CompletedTask;
        var number = path is null ? _externalRequest : ++_externalRequest; // activation cannot supersede a file request
        if (path is not null) _openRequest?.Cancel();
        return _externalSequence = ProcessExternalAsync(_externalSequence, path, number);
    }

    private async Task ProcessExternalAsync(Task previous, string? path, int number)
    {
        try
        {
            await previous;
            await _shownReady.Task;
            await _preferencesReady;
            if (_externalClosed || number != _externalRequest) return;
            if (WindowState == WindowState.Minimized) WindowState = _lastPersistentWindowState;
            if (OwnedWindows.LastOrDefault() is { } dialog) dialog.Activate(); else Activate();
            if (path is null) return;
            // A file-manager request must not replace the viewer's source behind its modal editor.
            if (_editorFinished is { } editor) await editor.Task.WaitAsync(_preferencesLifetime.Token);
            if (_externalClosed || number != _externalRequest) return;
            var folder = await Task.Run(() => Directory.Exists(path), _preferencesLifetime.Token);
            if (_externalClosed || number != _externalRequest) return;
            if (folder) await OpenFolderAsync(path); else await OpenAsync(path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"External image request failed: {ex}");
            if (!_externalClosed) ShowStatus(L.T("status.requestFailed"));
        }
    }

    /// <summary>Keeps the folder list and the position in step with the file on screen.</summary>
    private void TrackFolder(string path)
    {
        if (_slideshow?.Select(path) == false) StopSlideshow();
        if (_clipboardSources.ContainsKey(path))
        {
            StopWatchingFolder(); _selectionPaths = null; _folder = null; UpdateNavigation(); return;
        }
        if (_selectionPaths is not null && _selectionPaths.Contains(path, PathComparer))
        {
            if (_folder?.Select(path) != true) _ = ListFolderAsync(path);
            else UpdateNavigation();
            return;
        }
        if (_selectionPaths is not null) _folder = null;
        _selectionPaths = null;
        var folder = Path.GetDirectoryName(path);
        if (_folder is not null && folder is not null && PathComparer.Equals(_folder.Folder, folder))
        {
            if (_folder.Select(path))
            {
                UpdateNavigation();
                return;
            }
        }
        _folder = null;
        if (!PathComparer.Equals(folder, _watchedFolder)) StopWatchingFolder();
        UpdateNavigation();
        if (folder is not null)
            _ = ListFolderAsync(path);
    }

    private async Task ListFolderAsync(string current)
    {
        // Applying sort preferences must never enumerate clipboard storage or expand
        // a multi-file drop to all siblings of whichever file happens to be visible.
        if (_windowClosed || _viewerSuspended || _clipboardSources.ContainsKey(current)) return;
        var selection = _selectionPaths;
        _folderRequest?.Cancel();
        var request = new CancellationTokenSource();
        _folderRequest = request;
        _pendingFolderLoad = () => ListFolderAsync(current);
        UpdateNavigation();
        try
        {
            var settings = _preferences.Viewer;
            var folder = await Task.Run(() => selection is null
                ? ListFolder(current, request.Token, settings)
                : OrderedFolder(Path.GetDirectoryName(current)!, selection, current, settings, request.Token), request.Token);
            if (!request.IsCancellationRequested && _shownPath is not null && PathComparer.Equals(_shownPath, current))
            {
                _folder = folder;
                if (selection is null) WatchFolder(folder.Folder);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file stays viewable on its own; navigation is simply unavailable.
            System.Diagnostics.Trace.TraceWarning($"Listing the folder of {current} failed: {ex.Message}");
        }
        finally
        {
            if (_folderRequest == request) { _folderRequest = null; _pendingFolderLoad = null; }
            request.Dispose();
            if (!_windowClosed && !_viewerSuspended) { UpdateNavigation(); ScheduleViewerPrefetch(); }
        }
    }

    // Runs on a worker thread. Hidden and system files are skipped, like a file manager's default view.
    internal static ImageFolder ListFolder(string current, CancellationToken token, Picvium.Core.Settings.ViewerSettings? settings = null)
    {
        var folder = Path.GetDirectoryName(current) ?? throw new IOException($"{current} has no folder.");
        return OrderedFolder(folder, OpenableFiles(folder, token), current, settings ?? new(), token);
    }

    private static List<string> OpenableFiles(string folder, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            token.ThrowIfCancellationRequested();
            if (ExtensionCandidates.TryGetValue(Path.GetExtension(file), out var format) && format.IsAvailable)
                files.Add(file);
        }
        return files;
    }

    private void Navigate(NavigationStep step)
    {
        if (_folder?.Target(step) is not { } target)
            return;
        // Select at once, so repeated presses keep stepping while the previous image is still decoding.
        _browsingFolder = true;
        _folder.Select(target);
        UpdateNavigation();
        _ = LoadAsync(target, null, navigating: true);
    }

    /// <summary>A wheel, side button or key step. At an end of a list that does not wrap it says why nothing moves.</summary>
    private void Step(NavigationStep step)
    {
        if (_folder?.Target(step) is not null) { Navigate(step); return; }
        // Not over a running load or the reason why the shown file cannot be read.
        if (_folder is not { Count: > 0 } || !HasImage || _openRequest is not null) return;
        ShowStatus(L.T(step is NavigationStep.Previous or NavigationStep.First ? "nav.atFirst" : "nav.atLast"), autoDismiss: true);
    }

    private async Task PickAndOpenFolderAsync()
    {
        if (_pickerOpen)
            return;
        _pickerOpen = true;
        string? folder;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = L.T("picker.folderTitle"),
                AllowMultiple = false,
            });
            folder = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }
        finally
        {
            _pickerOpen = false;
        }
        if (folder is not null)
            await OpenFolderAsync(folder);
    }

    /// <summary>Shows the first image of a folder (natural file-name order).</summary>
    internal async Task OpenFolderAsync(string folder)
    {
        if (!await ConfirmQuickTransitionAsync()) return;
        if (_windowClosed || _viewerSuspended)
            return;
        folder = Path.GetFullPath(folder);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        _openRequest?.Cancel();
        _folderRequest?.Cancel();
        var request = new CancellationTokenSource();
        _folderRequest = request;
        _pendingFolderLoad = () => OpenFolderAsync(folder);
        ImageFolder? listed;
        var settings = _preferences.Viewer;
        try
        {
            listed = await Task.Run(() =>
            {
                var files = OpenableFiles(folder, request.Token);
                if (files.Count == 0) return null;
                return OrderedFolder(folder, files, null, settings, request.Token);
            }, request.Token);
            if (request.IsCancellationRequested || _windowClosed) return;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!request.IsCancellationRequested && !_windowClosed) ShowStatus(L.F("status.folderUnreadable", name));
            return;
        }
        finally
        {
            if (_folderRequest == request) { _folderRequest = null; _pendingFolderLoad = null; }
            request.Dispose();
        }
        _browsingFolder = false; StopSlideshow(); _selectionPaths = null;
        if (listed is null)
        {
            ShowEmpty();
            WatchFolder(folder);
            ShowStatus(L.F("status.folderEmpty", name));
            return;
        }
        _folder = listed;
        WatchFolder(folder);
        UpdateNavigation();
        await LoadAsync(listed.Current, null, navigating: true);
    }

    /// <summary>A file reached by navigation that cannot be shown: its name, size and position stay visible.</summary>
    private async Task ShowUnreadableAsync(string path, string message, CancellationToken token)
    {
        long? bytes;
        try
        {
            bytes = await Task.Run(() => new FileInfo(path).Length, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { bytes = null; }
        if (token.IsCancellationRequested || _windowClosed) return;
        StopAnimation();
        ReplaceBitmap(null);
        Viewer.IsVisible = false;
        EmptyState.IsVisible = false;
        _shownPath = path;
        _pageIndex = 0;
        _pageCount = 1;
        _fileInformation = null;
        _imageSize = default;
        var name = Path.GetFileName(path);
        FileNameText.Text = name;
        Title = $"{name} - Picvium";
        DimensionsInfo.Text = L.T("info.unreadable");
        DepthInfo.Text = FormatInfo.Text = ModifiedDateInfo.Text = ZoomInfo.Text = "";
        SizeInfo.Text = bytes is { } length ? ImageInfoText.FileSize(length) : "";
        InformationFileName.Text = name;
        ToolTip.SetTip(InformationFileName, path);
        ToolTip.SetTip(ImageInformationBar, $"{path}\n{message}");
        UpdatePageControls();
        UpdateView();
        ShowStatus($"{name}: {message}");
    }

    /// <summary>Decodes the shown file again and lists its folder again (new or removed files).</summary>
    private async Task Reload()
    {
        // The reload below already reads the original. Retain the pre-rotation point without decoding twice.
        EditingPosition? originalView = null;
        if (!await ConfirmQuickTransitionAsync(position => originalView = position)) return;
        if (_windowClosed || _shownPath is not { } path)
            return;
        StopViewerPrefetch(clearCache: true);
        _pdfDocument.Invalidate();
        _folderRequest?.Cancel();
        ResetThumbnails(null);
        _thumbnailCache.Clear(); // F5 also re-reads changed files' thumbnails
        if (_selectionPaths is { } selection) await OpenSelectionAsync(selection, path);
        else
        {
            _folder = null;
            await ReloadCurrentAsync(path);
        }
        if (_openRequest is null && PathComparer.Equals(path, _shownPath)) RestoreViewerPosition(originalView);
    }

    // A refresh, watcher update or rename keeps the document page and the view.
    private async Task ReloadCurrentAsync(string path)
    {
        var position = CaptureViewerPosition();
        await LoadAsync(path, _pageCount > 1 ? _pageIndex : null, navigating: true);
        if (!_windowClosed && _openRequest is null && HasImage && PathComparer.Equals(path, _shownPath))
            RestoreViewerPosition(position);
    }

    private void UpdateNavigation()
    {
        RefreshActionControls();
        PositionInfo.Text = PositionText();
        UpdateImageInformation(); // Keep full tooltip and text-width priorities in sync with the shown index.
        SyncThumbnails();
    }

    // "[i/n]" leads the status bar (T-UI-06); the page of a multi-page file follows it.
    private string PositionText()
    {
        if (_shownPath is null)
            return "";
        // The shown file, not a target that is still decoding.
        var file = _folder is { } folder && folder.IndexOf(_shownPath) is var index and >= 0
            ? $"[{index + 1}/{folder.Count}]"
            : _folderRequest is not null ? L.T("info.listing") : "[1/1]";
        return _pageCount > 1 ? $"{file} · {L.F("info.page", _pageIndex + 1, _pageCount)}" : file;
    }

    private string? PositionDetail()
    {
        if (_shownPath is null)
            return null;
        var file = _folder is { } folder && folder.IndexOf(_shownPath) is var index and >= 0
            ? L.F("info.positionDetail", index + 1, folder.Count)
            : _folderRequest is not null ? L.T("info.positionListing") : L.T("info.positionSingle");
        return _pageCount > 1 ? $"{file} · {L.F("info.pageDetail", _pageIndex + 1, _pageCount)}" : file;
    }

    /// <summary>Keys that belong to the viewer only when no menu or text field is using them.</summary>
    private bool ViewerOwnsKey(KeyEventArgs e)
    {
        if (AnyCommandMenuOpen)
            return false;
        var focused = FocusManager?.GetFocusedElement();
        if (focused is TextBox or SelectableTextBlock or MenuItem)
            return false;
        // Space and Enter activate a focused button, as everywhere else.
        return !(e.Key is Key.Space or Key.Enter && focused is Button);
    }


    private void OnDragOver(object? sender, DragEventArgs e)
        => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_windowClosed) return;
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (paths is not { Length: > 0 })
            return;
        e.Handled = true;
        try { await OpenPathsAsync(paths); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Opening dropped files failed: {ex}");
            if (!_windowClosed) ShowStatus(L.T("status.requestFailed"));
        }
    }

    /// <summary>Items dropped or pasted from a file manager: one folder, one file, or several files as their own list.</summary>
    private async Task OpenPathsAsync(string[] paths)
    {
        if (paths.Length > 1) { await OpenSelectionAsync(paths); return; }
        var folder = await Task.Run(() => Directory.Exists(paths[0]), _preferencesLifetime.Token);
        if (_windowClosed) return;
        if (folder) await OpenFolderAsync(paths[0]); else await OpenAsync(paths[0]);
    }

}
