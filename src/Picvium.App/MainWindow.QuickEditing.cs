using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Imaging;
using System.Runtime.InteropServices;
using PixelRect = Picvium.Core.Imaging.PixelRect;

namespace Picvium.App;

public partial class MainWindow
{
    private ImageEditorSession? _quickSession;
    private readonly EditHistory _quickHistory = new();
    private IDisposable? _quickSourceLease;
    private EditorPreview? _quickPreview;
    private bool _quickBusy, _quickAsking, _quickCloseConfirmed, _quickMosaicMode;
    private CancellationTokenSource? _quickRequest;
    private Task _quickOperation = Task.CompletedTask;
    private readonly Dictionary<Button, string> _quickButtonLabels = [];
    private Button _quickUndoButton = null!, _quickRedoButton = null!, _quickLeftButton = null!, _quickRightButton = null!, _quickMosaicButton = null!;
    private Button _quickSaveOriginalButton = null!, _quickSaveButton = null!, _quickCloseButton = null!;
    private NumericUpDown _quickStrength = null!;
    private StackPanel _quickMosaicFields = null!;
    private TextBlock _quickHint = null!;
    private TextBlock _quickRasterNote = null!;
    private bool QuickHasChanges => _quickHistory.IsModified;

    private void InitializeQuickEditing()
    {
        Button Button(string name, string key)
        {
            var button = new Button { Name = name, Content = CleanActionName(L.T(key)) };
            _quickButtonLabels.Add(button, key); return button;
        }
        _quickLeftButton = Button("QuickRotateLeft", "editor.rotateLeft");
        _quickRightButton = Button("QuickRotateRight", "editor.rotateRight");
        _quickMosaicButton = Button("QuickMosaic", "editor.mosaic");
        _quickUndoButton = Button("QuickUndo", "menu.edit.undo");
        _quickRedoButton = Button("QuickRedo", "menu.edit.redo");
        foreach (var button in new[] { _quickLeftButton, _quickRightButton, _quickMosaicButton, _quickUndoButton, _quickRedoButton })
            button.Click += OnActionClick;
        _quickSaveOriginalButton = Button("QuickSave", "edit.saveOriginal");
        Loc.SetTip(_quickSaveOriginalButton, "save.overwriteTitle");
        _quickSaveOriginalButton.Click += async (_, _) => await SaveOriginalAsync();
        _quickSaveButton = Button("QuickSaveAs", "save.title");
        _quickSaveButton.Click += async (_, _) => await SaveAsAsync();
        _quickCloseButton = Button("QuickClose", "common.close");
        _quickCloseButton.Click += async (_, _) => await ConfirmQuickTransitionAsync();
        _quickStrength = new NumericUpDown { Name = "QuickMosaicStrength", Width = 110,
            Minimum = (decimal)RegionEffectSettings.MinimumStrength, Maximum = (decimal)RegionEffectSettings.MaximumStrength,
            Value = (decimal)RegionEffectSettings.DefaultStrength, Increment = 1, FormatString = "0", ClipValueToMinMax = true };
        Loc.SetName(_quickStrength, "editor.regionStrength");
        _quickMosaicFields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false,
            Children = { Loc.Bind(new TextBlock { VerticalAlignment = VerticalAlignment.Center }, TextBlock.TextProperty, "editor.regionStrength"),
                _quickStrength } };
        _quickHint = new TextBlock { Name = "QuickEditHint", TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        _quickHint.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
        _quickRasterNote = Loc.Bind(new TextBlock { Name = "QuickRasterNote", TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false },
            TextBlock.TextProperty, "editor.rasterNote");
        var commands = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in new Control[] { _quickLeftButton, _quickRightButton, _quickMosaicButton, _quickUndoButton, _quickRedoButton, _quickSaveOriginalButton, _quickSaveButton, _quickCloseButton })
        { control.Margin = new Thickness(0, 0, 6, 6); commands.Children.Add(control); }
        _quickMosaicFields.Margin = new Thickness(0, 0, 6, 6);
        commands.Children.Insert(3, _quickMosaicFields);
        Loc.SetName(QuickEditHost, "viewer.quickEdit");
        QuickEditHost.Child = new ScrollViewer
        {
            Content = new StackPanel { Margin = new Thickness(12, 6), Spacing = 2, Children = { commands, _quickHint, _quickRasterNote } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        // Leave usable canvas space even when the filmstrip and long translated commands are both visible.
        void LimitPanel() => QuickEditHost.MaxHeight = Math.Clamp(Bounds.Height * 0.29, 104, 220);
        SizeChanged += (_, _) => LimitPanel();
        LimitPanel();
        InitializeQuickMosaicSelection();
        Closing += async (_, e) =>
        {
            if (e.Cancel || _quickCloseConfirmed || (_quickSession is null && !_quickBusy)) return;
            e.Cancel = true;
            if (_saveRequest is not null) { _saveRequest.Cancel(); return; }
            if (_quickBusy) _quickRequest?.Cancel();
            if (await ConfirmQuickTransitionAsync()) { _quickCloseConfirmed = true; Close(); }
        };
        Closed += (_, _) =>
        {
            _quickRequest?.Cancel();
            _ = DisposeQuickAfterCloseAsync();
        };
    }

    private async Task DisposeQuickAfterCloseAsync()
    {
        try { await _quickOperation; await DropQuickSessionAsync(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Viewer edit cleanup: {ex}"); }
    }

    private async Task<bool> EnsureQuickSessionAsync()
    {
        if (_quickSession is not null) return true;
        if (!CanEdit || _editorOpening || _shownPath is not { } path) return false;
        _quickBusy = true; UpdateQuickControls(); RefreshActionControls();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_preferencesLifetime.Token);
        _quickRequest = request;
        IDisposable? lease = LeaseSource(path);
        ImageEditorSession? session = null;
        try
        {
            StopSlideshow(); StopViewerPrefetch(); _rawFullRequest?.Cancel(); ClearPdfDetail(); HideStatus();
            session = await ImageEditorSession.CreateAsync(path, _pageCount > 1 ? _pageIndex : null, request.Token);
            var preview = await session.RenderAsync([], request.Token);
            var bitmap = await Task.Run(() => QuickBitmap(preview, _monitorProfile, request.Token), request.Token);
            if (_windowClosed || request.IsCancellationRequested) { bitmap.Dispose(); return false; }
            if (_fileInformation is { } info && session.OriginalInfo is { } sourceInfo)
                _fileInformation = info with { Source = sourceInfo };
            var position = CaptureViewerPosition();
            EndViewerPan();
            _quickSession = session; session = null; _quickSourceLease = lease; lease = null;
            _quickCloseConfirmed = false; _quickHistory.Clear(); _quickPreview = preview;
            QuickEditHost.IsVisible = true;
            ShowQuickBitmap(bitmap, preview.ImageSize, position);
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return false; }
        catch (Exception ex)
        { System.Diagnostics.Trace.TraceError($"Viewer edit: {ex}"); if (!_windowClosed) ShowStatus(L.T("status.editFailed")); return false; }
        finally
        {
            if (session is not null) await session.DisposeAsync(); lease?.Dispose();
            _quickRequest = null; _quickBusy = false; if (!_windowClosed) { UpdateQuickControls(); RefreshActionControls(); }
        }
    }

    private static WriteableBitmap QuickBitmap(EditorPreview preview, byte[]? profile, CancellationToken token)
    {
        var pixels = ImageColorManagement.ForDisplay(preview.Bgra, preview.PixelSize.Width, preview.PixelSize.Height, profile, token);
        var bitmap = new WriteableBitmap(new PixelSize(preview.PixelSize.Width, preview.PixelSize.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using var buffer = bitmap.Lock();
            for (var y = 0; y < preview.PixelSize.Height; y++)
            { token.ThrowIfCancellationRequested(); Marshal.Copy(pixels, y * preview.PixelSize.Width * 4, buffer.Address + (nint)y * buffer.RowBytes, preview.PixelSize.Width * 4); }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private void ShowQuickBitmap(WriteableBitmap bitmap, ImagePixelSize size, EditingPosition? position = null)
    {
        ReplaceBitmap(bitmap); _imageSize = size; UpdateFileTitle();
        if (position is null) UpdateView(); else RestoreViewerPosition(position);
        UpdateQuickControls();
    }

    private Task QuickRotateAsync(ImageEdit edit)
        => _quickOperation = ChangeQuickHistoryAsync(edit, 0);

    private Task QuickUndoAsync() => _quickOperation = ChangeQuickHistoryAsync(null, -1);
    private Task QuickRedoAsync() => _quickOperation = ChangeQuickHistoryAsync(null, 1);

    private async Task ChangeQuickHistoryAsync(ImageEdit? edit, int direction)
    {
        if (_quickBusy || _saveRequest is not null || _quickAsking) return;
        if (_quickSelectionOrigin is not null)
        { if (direction < 0) CancelQuickSelection(); return; }
        if (!await EnsureQuickSessionAsync() || _quickSession is not { } session) return;
        if (edit is null && !(direction < 0 ? _quickHistory.CanUndo : _quickHistory.CanRedo)) return;
        var checkpoint = _quickHistory.Capture();
        if (edit is not null) _quickHistory.Apply(edit); else if (direction < 0) _quickHistory.Undo(); else _quickHistory.Redo();
        _quickBusy = true; UpdateQuickControls(); RefreshActionControls();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_preferencesLifetime.Token);
        _quickRequest = request; var committed = false;
        try
        {
            var preview = await session.RenderAsync(_quickHistory.Edits, request.Token);
            var bitmap = await Task.Run(() => QuickBitmap(preview, _monitorProfile, request.Token), request.Token);
            if (_windowClosed || request.IsCancellationRequested) { bitmap.Dispose(); return; }
            var step = direction < 0 ? checkpoint.Applied[^1] : _quickHistory.Edits[^1];
            _offset = EditingPosition.Transform(_offset, step.Kind, direction < 0);
            _quickPreview = preview; _quickSelection = null; ShowQuickBitmap(bitmap, preview.ImageSize); committed = true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        { System.Diagnostics.Trace.TraceError($"Viewer edit render: {ex}"); if (!_windowClosed) ShowStatus(L.T("status.editFailed")); }
        finally
        {
            if (!committed) _quickHistory.Restore(checkpoint);
            _quickRequest = null; _quickBusy = false;
            if (!_windowClosed) { UpdateQuickControls(); UpdateFileTitle(); RefreshActionControls(); }
        }
    }

    private Task BeginQuickMosaicAsync() => _quickOperation = OpenQuickMosaicAsync();
    private async Task OpenQuickMosaicAsync()
    {
        if (_quickBusy || _quickAsking || !await EnsureQuickSessionAsync()) return;
        _quickMosaicMode = !_quickMosaicMode; _quickSelection = null;
        _wheel = _zoomWheel = 0;
        ViewerHost.Focus();
        UpdateQuickControls(); UpdateQuickSelectionOverlay(); UpdateViewerCursor(); UpdateFileTitle();
    }

    private Task ApplyQuickMosaicAsync()
    {
        if (_quickSelection is not { } area || _quickBusy) return Task.CompletedTask;
        return _quickOperation = CommitQuickMosaicAsync(area);
    }

    private async Task CommitQuickMosaicAsync(PixelRect area)
    {
        var strength = _quickStrength.Value ?? (decimal)RegionEffectSettings.DefaultStrength;
        _quickStrength.Value = strength;
        await ChangeQuickHistoryAsync(ImageEdit.Mosaic(new(area, (double)strength)), 0);
        // A refused or failed render leaves no pending area behind; the next drag starts a new one.
        if (_windowClosed || _quickSelection != area) return;
        _quickSelection = null; UpdateQuickControls(); UpdateFileTitle();
    }

    private void UpdateQuickControls()
    {
        if (_quickHint is null) return;
        var ready = _quickSession is not null && CanSave;
        _quickHint.Text = L.T(_quickMosaicMode ? "viewer.mosaicHint" : "editor.previewNote");
        _quickMosaicFields.IsVisible = _quickMosaicMode;
        _quickRasterNote.IsVisible = _quickSession?.NeedsRasterNotice == true;
        _quickStrength.IsEnabled = ready;
        _quickSaveOriginalButton.IsEnabled = ready && _quickHistory.IsModified && OriginalWritable;
        _quickSaveButton.IsEnabled = ready; _quickCloseButton.IsEnabled = ready;
        RefreshActionControls(); UpdateQuickSelectionOverlay();
    }

    private async Task DropQuickSessionAsync()
    {
        _quickRequest?.Cancel();
        var session = _quickSession; _quickSession = null; _quickBusy = true;
        EndQuickSelection(); _quickSelection = null; _quickMosaicMode = false; _wheel = _zoomWheel = 0;
        try { if (session is not null) await session.DisposeAsync(); }
        finally
        {
            _quickSourceLease?.Dispose(); _quickSourceLease = null;
            _quickHistory.Clear(); _quickPreview = null; _quickBusy = false;
            if (!_windowClosed) { QuickEditHost.IsVisible = false; UpdateQuickControls(); UpdateFileTitle(); UpdateViewerCursor(); }
        }
    }

    private async Task<bool> ConfirmQuickTransitionAsync(Action<EditingPosition?>? deferRestore = null)
    {
        if (_quickSession is null && !_quickBusy) return true;
        if (_quickAsking || _saveRequest is not null) return false;
        if (_quickBusy) await _quickOperation;
        if (_quickAsking || _saveRequest is not null || _windowClosed) return false;
        if (_quickSession is null) return true;
        CancelQuickSelection();
        _quickAsking = true; UpdateQuickControls();
        try
        {
            if (QuickHasChanges)
            {
                // "Save" writes over the source when it can (user request 2026-11-05); the question itself names the
                // overwrite, so that choice is the explicit confirmation. Other sources still pick a new file.
                var overwrite = OriginalWritable;
                var choice = await ChoiceDialog.ShowAsync(this, L.T("edit.confirmTitle"),
                    L.F(overwrite ? "edit.confirmOverwrite" : "edit.confirmMessage", Path.GetFileName(_shownPath)),
                    [L.T(overwrite ? "edit.saveOriginal" : "edit.save"), L.T("edit.discard"), L.T("common.cancel")], 0, 2);
                if (choice == 2) return false;
                if (choice == 0)
                {
                    _quickAsking = false;
                    if (!await (overwrite ? SaveOriginalAsync(confirmed: true) : SaveAsAsync())) return false;
                    return _quickSession is null;
                }
            }
            var path = _shownPath; var page = _pageCount > 1 ? _pageIndex : (int?)null;
            var position = CaptureViewerPosition();
            if (position is { } view)
            {
                // Discard also reverses the orientation of the point at the viewport centre.
                var pan = _offset;
                foreach (var step in _quickHistory.Edits.Reverse())
                    pan = EditingPosition.Transform(pan, step.Kind, undo: true);
                var original = Picvium.Core.Viewing.ViewFit.DisplaySize(_quickSession.OriginalSize, _zoom, RenderScaling);
                position = EditingPosition.From(original, pan, RenderScaling, view.Fit, view.WidthFit, view.Top);
            }
            await DropQuickSessionAsync();
            if (deferRestore is not null) deferRestore(position);
            else if (!_windowClosed && path is not null)
            {
                await LoadAsync(path, page, navigating: true);
                if (PathComparer.Equals(path, _shownPath)) RestoreViewerPosition(position);
            }
            return true;
        }
        finally { _quickAsking = false; if (!_windowClosed) { UpdateQuickControls(); UpdateMetadata(); } }
    }
}
