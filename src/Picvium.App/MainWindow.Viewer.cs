using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Picvium.Core.Imaging;
using Picvium.Core.Viewing;
using Picvium.Imaging;
using Picvium.App.Platform;
using Picvium.App.Localization;

namespace Picvium.App;

// Viewer surface: file.open and Fit display (T1-01, formats T1-FMT-B1). Decoding never runs on the UI thread.
public partial class MainWindow
{
    // Built from the format registry, so the dialog lists exactly what the decoder opens. No Apple UTIs: macOS
    // then filters by these extensions (UNVERIFIED until a macOS run).
    private async Task<FilePickerFileType> OpenableImagesAsync()
    {
        var token = _preferencesLifetime.Token;
        var formats = await Task.Run(() => ImageFormats.All, token);
        token.ThrowIfCancellationRequested();
        return new(L.T("picker.supported"))
        {
            Patterns = formats.SelectMany(f => f.Extensions).Select(e => "*." + e).ToArray(),
            MimeTypes = formats.SelectMany(f => f.MimeTypes).Distinct().ToArray(),
        };
    }

    // Same patterns as FilePickerFileTypes.All, with a translated label.
    private static FilePickerFileType AnyFile => new(L.T("picker.all"))
    {
        Patterns = ["*.*"],
        MimeTypes = ["*/*"],
        AppleUniformTypeIdentifiers = ["public.item"],
    };

    private CancellationTokenSource? _openRequest;
    private bool _viewerSuspended, _resumePlayback;
    private (string Path, int? Page, bool Navigating)? _pendingViewerLoad;
    private Func<Task>? _pendingFolderLoad, _resumeViewerLoad;
    private IDisposable? _resumeViewerLease;
    private IDisposable? _statusDismissal, _loadingNotice;
    // Native decoders may finish after cancellation. Rapid navigation queues only the latest request instead
    // of starting a full-size native decode for every key press alongside those still winding down.
    private static readonly SemaphoreSlim ViewerDecodeSlot = new(1);
    private ImagePixelSize _imageSize;
    private bool _pickerOpen;
    private string? _shownPath;
    private int _pageIndex, _pageCount = 1;
    private int? _requestedPage;

    private void InitializeViewer()
    {
        ViewerHost.SizeChanged += (_, _) => UpdateFit();
        ImageInformationBar.SizeChanged += (_, _) => UpdateImageInformation();
        ScalingChanged += (_, _) => UpdateFit();
        InitializeAnimation();
        InitializeNavigation();
        InitializeFolderWatcher();
        InitializeMonitorColor();
        InitializeSlideshow();
        InitializeQuickEditing();
        InitializeZoom();
        InitializeFullScreenCursor();
        InitializePdfView();
        InitializeTools();
        InitializeMetadata();
        InitializeInformationTools();
        InitializeThumbnails();
        Closed += (_, _) =>
        {
            _windowClosed = true;
            HideStatus();
            HidePageHint();
            HideZoomHint();
            _openRequest?.Cancel();
            StopViewerPrefetch(clearCache: true);
            _resumeViewerLoad = null;
            _resumeViewerLease?.Dispose(); _resumeViewerLease = null;
            _saveRequest?.Cancel();
            ReplaceBitmap(null);
            ReleaseUnusedClipboardSources();
        };
    }

    // Preferences can take time to flush after the user clicks Close. Do not make
    // that period compete with image work. A cancelled close resumes the last request.
    private void SuspendViewerWorkForClose()
    {
        if (_windowClosed || _viewerSuspended) return;
        _viewerSuspended = true;
        StopViewerPrefetch();
        if (_openRequest is { IsCancellationRequested: false } && _pendingViewerLoad is { } load)
        {
            _resumeViewerLease = LeaseSource(load.Path);
            _resumeViewerLoad = () => LoadAsync(load.Path, load.Page, load.Navigating);
        }
        else if (_folderRequest is { IsCancellationRequested: false }) _resumeViewerLoad = _pendingFolderLoad;
        _openRequest?.Cancel();
        _folderRequest?.Cancel();
        _rawFullRequest?.Cancel();
        if (_pdfDetailRequest is not null) ClearPdfDetail();
        _watchTimer.Stop();
        if (_watchRefreshRequest is not null)
        {
            _watchDirty = _watchAllPixels = true;
            _watchRefreshRequest.Cancel();
        }
        foreach (var request in _loadingThumbnails.Values.ToArray()) request.Cancel();
        _slideTimer.Stop();
        KeepSlideshowAwake();
        _resumePlayback = _playPauseShowsPause;
        if (_resumePlayback || _frameRequest is not null) Pause();
    }

    private void ResumeViewerWorkAfterCancelledClose()
    {
        if (_windowClosed || !_viewerSuspended) return;
        _viewerSuspended = false;
        if (IsVisible) _shownReady.TrySetResult();
        var resume = _resumeViewerLoad;
        _resumeViewerLoad = null;
        if (_resumePlayback) Play();
        _resumePlayback = false;
        if (_watchDirty) _watchTimer.Start();
        if (_wantedThumbnails.Count > 0) ScheduleThumbnails();
        if (resume is not null) _ = resume();
        _resumeViewerLease?.Dispose(); _resumeViewerLease = null;
        UpdatePdfDetail(); ScheduleSlide(); ScheduleViewerPrefetch();
    }

    private async Task PickAndOpenAsync()
    {
        if (_pickerOpen)
            return;
        _pickerOpen = true;
        string? path;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("picker.openTitle"),
                AllowMultiple = false,
                FileTypeFilter = [await OpenableImagesAsync(), AnyFile],
            });
            path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        finally
        {
            // Released before decoding, so a new pick can supersede a slow load.
            _pickerOpen = false;
        }
        if (path is not null)
            await OpenAsync(path);
    }

    private Task OpenAsync(string path, int? page = null) => LoadAsync(path, page, navigating: false);

    /// <summary>
    /// Decodes and shows <paramref name="path"/>. An open from the dialog, a drop or a page change keeps the previous
    /// image when the file cannot be shown; folder navigation shows the failed file instead, so stepping continues.
    /// </summary>
    private async Task LoadAsync(string path, int? page, bool navigating)
    {
        if (_windowClosed || _viewerSuspended) return;
        path = Path.GetFullPath(path);
        // Restoring a discarded edit can itself reload the previous source. Keep a
        // newly pasted image alive for the whole transition, including that reload.
        using var sourceLease = LeaseSource(path);
        // An unreadable direct open or a deleted navigation target leaves the old
        // image on screen. It must be the source, never its discarded preview.
        if (!await ConfirmQuickTransitionAsync())
        { if (_shownPath is { } shown) _folder?.Select(shown); UpdateNavigation(); return; }
        if (_windowClosed || _viewerSuspended) return;
        if (!PathComparer.Equals(_shownPath, path) && (_openRequest is not null || _pdfDocument.OpenCount > 0))
            _ = _pdfDocument.ClearAsync();
        HidePageHint();
        HideZoomHint();
        // A newer request supersedes the previous one; its result is discarded if it still arrives.
        _openRequest?.Cancel();
        StopViewerPrefetch();
        _slideTimer.Stop();
        ClearPdfDetail();
        _folderRequest?.Cancel();
        _saveRequest?.Cancel();
        var request = new CancellationTokenSource();
        _openRequest = request;
        _pendingViewerLoad = (path, page, navigating);
        _animationLoading = false;
        var token = request.Token;
        var name = Path.GetFileName(path);
        _requestedPage = page;
        UpdatePageControls();
        if (page is null)
            ScheduleLoadingNotice(name, request);
        try
        {
            // A PDF page has no native pixel size. Rasterize for the available displays, including a later
            // full-screen switch, while retaining the existing 4096-pixel vector rendering bound.
            var pdfRenderSize = (int)Math.Clamp(Math.Ceiling(Math.Max(
                Screens.All.Select(s => (double)Math.Max(s.Bounds.Width, s.Bounds.Height)).DefaultIfEmpty().Max(),
                Math.Max(ViewerHost.Bounds.Width, ViewerHost.Bounds.Height) * RenderScaling)), 1024, 4096);
            var profile = _monitorProfile;
            var rawMode = _preferences.Viewer.RawMode;
            var (bitmap, size, format, decodedPage, pageCount, information) = await Task.Run(async () =>
            {
                var cached = CachedViewerFrame(ViewerCacheKey.Read(path, page));
                if (cached is not null)
                {
                    Interlocked.Increment(ref ViewerCacheHits);
                    return (cached.CreateBitmap(token, profile), cached.Size, cached.Format, cached.Page, cached.PageCount, cached.Information);
                }
                await ViewerDecodeSlot.WaitAsync(token).ConfigureAwait(false);
                try { return DecodeToBitmap(path, token, page, pdfRenderSize, profile, rawMode > 0 && IsRawPath(path)); }
                finally { ViewerDecodeSlot.Release(); }
            }, token);
            if (token.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }
            // Commit a switch out of a dropped list only when the new image is ready.
            if (!navigating && page is null)
            {
                _browsingFolder = false;
                StopSlideshow();
                if (_selectionPaths is not null) { _selectionPaths = null; _folder = null; }
            }
            _shownPath = path;
            _pageIndex = decodedPage;
            _pageCount = pageCount;
            _fileInformation = information;
            RememberOpened(path);
            ShowImage(bitmap, size, name);
            if (page is null) ShowPageHint();
            TrackFolder(path);
            if (rawMode == 1 && information.Source.IsRaw && information.Source.IsPreview)
                await ReplaceRawPreviewAsync(path, page, pdfRenderSize, token);
            if (AnimationDecoder.CanAnimate(format))
            {
                // No edits on a file that may still turn into an animation (they would be replaced).
                _animationLoading = true;
                UpdateEditControls();
                try { await LoadAnimationAsync(path, name, token); }
                finally
                {
                    if (_openRequest == request)
                    {
                        _animationLoading = false;
                        UpdateEditControls();
                    }
                }
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException
            or IOException or UnauthorizedAccessException or ImageDecodeException)
        {
        }
        catch (ImageDecodeException ex) when (!token.IsCancellationRequested)
        {
            if (navigating)
            {
                await ShowUnreadableAsync(path, Describe(ex.Failure), token);
                if (!token.IsCancellationRequested && !_windowClosed) TrackFolder(path);
            }
            else
                ShowStatus(L.F("status.message", name, Describe(ex.Failure)));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException && navigating
            && !token.IsCancellationRequested)
        {
            // Deleted or moved since the folder was listed: drop it and stay where we are.
            ForgetRemovedFile(path);
            if (PathComparer.Equals(_shownPath, path)) ShowEmpty();
            else if (_shownPath is not null)
                _folder?.Select(_shownPath);
            UpdateNavigation();
            ShowStatus(L.F("status.missingRemoved", name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !token.IsCancellationRequested)
        {
            if (navigating)
            {
                await ShowUnreadableAsync(path, L.T("status.unreadableFile"), token);
                if (!token.IsCancellationRequested && !_windowClosed) TrackFolder(path);
            }
            else
                ShowStatus(L.F("status.unreadable", name));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            // The request is fire-and-forget from the UI; never let a failure disappear silently.
            System.Diagnostics.Trace.TraceError($"Opening {name} failed: {ex}");
            ShowStatus(L.F("status.openFailed", name));
        }
        finally
        {
            if (_openRequest == request)
            {
                CancelLoadingNotice();
                _openRequest = null;
                _pendingViewerLoad = null;
                _requestedPage = null;
                if (!_windowClosed && !_viewerSuspended)
                {
                    UpdatePageControls(); UpdateEditControls(); UpdatePdfDetail(); ScheduleViewerPrefetch(); ScheduleSlide();
                    if (_monitorReloadPending && !_editorOpening) _ = RefreshMonitorProfileAsync();
                }
            }
            request.Dispose();
            ReleaseUnusedClipboardSources();
        }
    }

    // Runs on a worker thread: engine pixels are converted once, straight into the bitmap memory.
    private (WriteableBitmap Bitmap, ImagePixelSize Size, ImageFileFormat Format, int Page, int PageCount, FileInformation Information) DecodeToBitmap(string path,
        CancellationToken token, int? page = null, int? pdfRenderSize = null, byte[]? profile = null, bool rawPreview = false)
    {
        var key = ViewerCacheKey.Read(path, page);
        if (CachedViewerFrame(key) is { } cached)
        {
            Interlocked.Increment(ref ViewerCacheHits);
            return (cached.CreateBitmap(token, profile), cached.Size, cached.Format, cached.Page, cached.PageCount, cached.Information);
        }
        Interlocked.Increment(ref ViewerNativeDecodes);
        using var decoded = ImageDecoder.DetectFormat(path,token)==ImageFileFormat.Pdf
            ? _pdfDocument.Decode(path, page ?? 0, pdfRenderSize, null, token)
            : rawPreview ? ImageDecoder.DecodeRawPreview(path, 2048, token)
            : ImageDecoder.Decode(path, token, page: page, pdfRenderSize: pdfRenderSize);
        var file = new FileInfo(path);
        var information = new FileInformation(decoded.Format, decoded.SourceInfo, file.Length,
            FileTimestamps.Read(file), path, decoded.PdfPageSize);
        if (Cacheable(decoded.Format) && decoded.Size.PixelCount * 4 <= ViewerCacheEntryLimit)
        {
            var frame = CaptureViewerFrame(decoded, information, token);
            if (ViewerCacheKey.Read(path, page) == key) StoreViewerFrame(key, frame, token);
            return (frame.CreateBitmap(token, profile), decoded.Size, decoded.Format, decoded.Page, decoded.PageCount, information);
        }
        decoded.ApplyDisplayProfile(profile, token);
        var bitmap = new WriteableBitmap(new PixelSize(decoded.Size.Width, decoded.Size.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using (var buffer = bitmap.Lock())
                decoded.CopyBgraTo(buffer.Address, buffer.RowBytes, token);
            return (bitmap, decoded.Size, decoded.Format, decoded.Page, decoded.PageCount, information);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private void ShowImage(Bitmap bitmap, ImagePixelSize size, string name)
    {
        StopAnimation();
        ReplaceBitmap(bitmap);
        _imageSize = size;
        EmptyState.IsVisible = false;
        Viewer.IsVisible = true;
        HideStatus();
        FileNameText.Text = name;
        Title = $"{name} - Picvium";
        RefreshActionsOnce(() =>
        {
            ApplyOpeningZoom();
            UpdateFit();
            UpdatePageControls();
        });
    }

    private void UpdatePageControls()
    {
        PageControls.IsVisible = _pageCount > 1;
        if (_pageCount <= 1) HidePageHint();
        RefreshActionControls();
        PagePosition.Text = $"{_pageIndex + 1} / {_pageCount}";
        UpdateImageInformation();
    }

    private void ChangePage(int delta)
    {
        HidePageHint();
        if (_shownPath is null || _pageCount <= 1)
            return;
        var target = (_requestedPage ?? _pageIndex) + delta;
        if (target >= 0 && target < _pageCount)
        {
            var path = _shownPath;
            _ = OpenAsync(path, target);
        }
    }

    private void ReplaceBitmap(Bitmap? bitmap)
    {
        HidePixelInspector();
        HideZoomHint();
        ClearPdfDetail();
        var previous = Viewer.Source as Bitmap;
        Viewer.Source = bitmap;
        previous?.Dispose();
    }

    // Window/scaling changes keep the zoom mode: a fitted image refits, a manual zoom keeps its scale (T1-03).
    private void UpdateFit() => UpdateView();

    private void ShowStatus(string message, bool autoDismiss = false)
    {
        HideStatus();
        if (_windowClosed) return;
        StatusText.Text = message;
        StatusBanner.IsVisible = true;
        if (autoDismiss)
            _statusDismissal = DispatcherTimer.RunOnce(HideStatus, TimeSpan.FromSeconds(3));
    }

    // Most pictures open at once. A notice for every step would only flash, so it waits for a noticeable delay.
    private void ScheduleLoadingNotice(string name, CancellationTokenSource request)
    {
        CancelLoadingNotice();
        _loadingNotice = DispatcherTimer.RunOnce(() =>
        {
            _loadingNotice = null;
            if (_openRequest == request && !request.IsCancellationRequested) ShowStatus(L.F("status.loading", name));
        }, TimeSpan.FromMilliseconds(200));
    }

    private void CancelLoadingNotice()
    {
        _loadingNotice?.Dispose();
        _loadingNotice = null;
    }

    private void HideStatus()
    {
        CancelLoadingNotice();
        _statusDismissal?.Dispose();
        _statusDismissal = null;
        StatusBanner.IsVisible = false;
    }

    private static string Describe(ImageDecodeFailure failure) => failure switch
    {
        ImageDecodeFailure.UnsupportedFormat => L.T("decode.unsupported"),
        ImageDecodeFailure.TooLarge => L.T("decode.tooLarge"),
        ImageDecodeFailure.Blocked => L.T("decode.blocked"),
        _ => L.T("decode.corrupt"),
    };
}
