using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Picvium.Core.Viewing;
using Picvium.App.Localization;

namespace Picvium.App;

// Zoom, pan and full screen (T1-03, D-039). Each new image starts fitted to the window; +/-, Ctrl+wheel (at the
// pointer), 0 (fit), 1 (1:1) and a click (fit <-> 1:1 at the clicked point) change it. A drag pans an image that is
// larger than the window. The plain wheel steps through the folder, like ACDSee and FastStone.
public partial class MainWindow
{
    private const double DragThreshold = 4;
    private readonly TranslateTransform _pan = new();
    private bool _fitMode = true;
    private bool _pdfWidthFit, _pdfWidthAtTop;
    private bool _viewerWidthFit;
    private double _zoom;
    private DipVector _offset;
    private bool _smooth;
    private Point? _dragStart;
    private DipVector _dragOrigin;
    private bool _dragged;
    private IPointer? _panPointer;
    private MouseButton _panButton;
    private ViewerCursors? _viewerCursors;
    private double _wheel, _zoomWheel;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;
    private bool _showToolBar = true, _showStatusBar = true;
    private int _contextRequestSerial;

    private void InitializeZoom()
    {
        InitializeViewerGestures();
        Viewer.RenderTransform = _pan;
        ViewerHost.PointerPressed += OnViewerPointerPressed;
        ViewerHost.PointerMoved += OnViewerPointerMoved;
        ViewerHost.PointerReleased += OnViewerPointerReleased;
        ViewerHost.PointerCaptureLost += (_, _) => EndViewerPan();
        Deactivated += (_, _) => EndViewerPan();
        Closed += (_, _) =>
        {
            _windowClosed = true;
            EndViewerPan();
            Viewer.Cursor = ViewerHost.Cursor = Cursor.Default;
            _viewerCursors?.Dispose(); _viewerCursors = null;
        };
        ViewerHost.PointerWheelChanged += OnViewerWheel;
        ViewerLayout.AddHandler(ContextRequestedEvent, OnViewerContextRequested, RoutingStrategies.Tunnel);
        ImageInformationBar.AddHandler(ContextRequestedEvent, OnViewerContextRequested, RoutingStrategies.Tunnel);
        UpdateZoomControls();
    }

    private DipSize Viewport => new(ViewerHost.Bounds.Width, ViewerHost.Bounds.Height);

    private double FitZoom => IsPdfPageView && _fileInformation?.PdfPageSize is { } page
        ? Math.Min(1, Math.Min(Viewport.Width / (page.WidthPoints * PdfDisplayDpi / 72), Viewport.Height / (page.HeightPoints * PdfDisplayDpi / 72)))
        : ViewFit.FitZoom(_imageSize, Viewport, RenderScaling,
            allowUpscale: _preferences.Viewer.EnlargeSmall || _fileInformation?.Format == Picvium.Imaging.ImageFileFormat.Pdf);

    private DipSize DisplayedImageSize(double zoom) => IsPdfPageView && _fileInformation?.PdfPageSize is { } page
        ? new(page.WidthPoints * PdfDisplayDpi / 72 * zoom, page.HeightPoints * PdfDisplayDpi / 72 * zoom)
        : ViewFit.DisplaySize(_imageSize, zoom, RenderScaling);

    private bool HasImage => Viewer.IsVisible && Viewer.Source is not null && !_imageSize.IsEmpty;

    /// <summary>Images fit the whole viewport; an opening PDF fits the width and starts at the top.</summary>
    private void ResetView(bool fitPdfWidth = false)
    {
        EndViewerPan();
        _fitMode = true;
        _viewerWidthFit = false;
        _pdfWidthFit = _pdfWidthAtTop = fitPdfWidth;
        _offset = default;
    }

    /// <summary>Lays the image out for the current zoom and pan.</summary>
    private void UpdateView() => RefreshActionsOnce(UpdateViewLayout);

    private void UpdateViewLayout()
    {
        if (!HasImage)
        {
            UpdateViewerCursor();
            UpdateZoomControls();
            UpdateEditControls();
            return;
        }
        var before = DisplayedImageSize(_zoom);
        if (_fitMode)
        {
            _zoom = _pdfWidthFit && IsPdfPageView && _fileInformation?.PdfPageSize is { } page
                ? Math.Min(1, Viewport.Width / (page.WidthPoints * PdfDisplayDpi / 72))
                : _viewerWidthFit ? Math.Min(_preferences.Viewer.EnlargeSmall ? ViewZoom.Maximum : 1, Viewport.Width * RenderScaling / _imageSize.Width) : FitZoom;
        }
        var display = DisplayedImageSize(_zoom);
        if (_fitMode)
            _offset = _viewerWidthFit || (_pdfWidthFit && IsPdfPageView)
                ? _pdfWidthAtTop ? new DipVector(0, Math.Max(0, (display.Height - Viewport.Height) / 2))
                    : ViewZoom.ZoomAt(_offset, default, before, display)
                : default;
        Viewer.Width = display.Width;
        Viewer.Height = display.Height;
        _offset = ViewZoom.ClampPan(_offset, display, Viewport);
        _pan.X = _offset.X;
        _pan.Y = _offset.Y;
        _displayZoom = _zoom;
        RenderOptions.SetBitmapInterpolationMode(Viewer, Interpolation(_zoom));
        UpdateViewerCursor();
        UpdateImageInformation();
        UpdateZoomControls();
        UpdateEditControls();
        UpdatePdfDetail();
        UpdateQuickSelectionOverlay();
    }

    private void UpdateViewerCursor()
    {
        ViewerCursors? old = null;
        var cursor = Cursor.Default;
        if (HasImage)
        {
            var scaling = Math.Clamp(RenderScaling, 1, 4);
            if (_viewerCursors is null || Math.Abs(_viewerCursors.Scaling - scaling) > 1e-6)
            {
                old = _viewerCursors;
                _viewerCursors = new ViewerCursors(scaling);
            }
            var display = DisplayedImageSize(_zoom);
            var pannable = display.Width > Viewport.Width + 0.5 || display.Height > Viewport.Height + 0.5;
            if (pannable) cursor = _dragStart is not null ? _viewerCursors.ClosedHand : _viewerCursors.OpenHand;
            else if (_fitMode && _zoom < 1 - 1e-9) cursor = _viewerCursors.ZoomIn;
        }
        if (_quickMosaicMode && _dragStart is null) cursor = _quickCrosshair;
        if (_cursorHidden) cursor = _noCursor ??= new Cursor(StandardCursorType.None);
        Viewer.Cursor = cursor;
        ViewerHost.Cursor = _cursorHidden || _quickMosaicMode || _dragStart is not null ? cursor : Cursor.Default;
        old?.Dispose();
    }

    private void EndViewerPan()
    {
        _dragStart = null; _dragged = false;
        var pointer = _panPointer; _panPointer = null;
        if (pointer?.Captured == ViewerHost) pointer.Capture(null);
        if (!_windowClosed) UpdateViewerCursor();
    }

    // "부드럽게" off: the default mode, smooth when shrinking and pixel-exact from 1:1 up (each image pixel stays a
    // crisp square). On: high-quality filtering at every zoom.
    private BitmapInterpolationMode Interpolation(double zoom)
        => _smooth || _fileInformation?.Format == Picvium.Imaging.ImageFileFormat.Pdf ? BitmapInterpolationMode.HighQuality
            : zoom >= 1 - 1e-9 ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality;

    private void SetZoom(double zoom, DipVector anchor = default)
    {
        if (!HasImage)
            return;
        var floor = Math.Min(ViewZoom.Steps[0], FitZoom);
        zoom = Math.Clamp(zoom, floor, ViewZoom.Maximum);
        var before = DisplayedImageSize(_zoom);
        var after = DisplayedImageSize(zoom);
        _offset = ViewZoom.ZoomAt(_offset, anchor, before, after);
        _zoom = zoom;
        _fitMode = false;
        _pdfWidthFit = false;
        _viewerWidthFit = false;
        UpdateView();
        ShowZoomHint();
    }

    private void ZoomIn(DipVector anchor = default) => SetZoom(ViewZoom.In(_zoom), anchor);

    private void ZoomOut(DipVector anchor = default)
    {
        if (_zoom > FitZoom + 1e-9) SetZoom(ViewZoom.Out(_zoom, FitZoom), anchor);
    }

    private void FitToWindow()
    {
        if (!HasImage)
            return;
        ResetView();
        UpdateView();
        ShowZoomHint();
    }

    private void ActualSize(DipVector anchor = default) => SetZoom(1, anchor);

    private void ToggleSmooth()
    {
        _smooth = !_smooth;
        PreferencesChanged();
        UpdateView();
    }

    private void UpdateZoomControls()
    {
        RefreshActionControls();
        ToolTip.SetTip(ZoomInfo, HasImage ? L.T(_fitMode ? "info.zoomFit" : "info.zoomManual") : null);
    }

    private DipVector AnchorAt(Point point) => new(point.X - ViewerHost.Bounds.Width / 2, point.Y - ViewerHost.Bounds.Height / 2);

    private void OnViewerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Touch || _dragStart is not null || _quickSelectionOrigin is not null) return;
        var buttons = e.GetCurrentPoint(ViewerHost).Properties;
        // The side buttons step like the arrow keys, also past a file that cannot be shown.
        if (buttons.PointerUpdateKind is PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)
        {
            if (_quickMosaicMode) return;
            Step(buttons.PointerUpdateKind == PointerUpdateKind.XButton1Pressed ? NavigationStep.Previous : NavigationStep.Next);
            e.Handled = true;
            return;
        }
        if (!HasImage) return;
        if (buttons.IsMiddleButtonPressed) _panButton = MouseButton.Middle;
        else if (buttons.IsLeftButtonPressed && !_quickMosaicMode) _panButton = MouseButton.Left;
        else return;
        ViewerHost.Focus();
        _dragStart = e.GetPosition(ViewerHost);
        _dragOrigin = _offset;
        _dragged = false;
        _panPointer = e.Pointer;
        e.Pointer.Capture(ViewerHost);
        UpdateViewerCursor();
        e.Handled = true;
    }

    private void OnViewerPointerMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _panPointer || _dragStart is not { } start)
            return;
        var delta = e.GetPosition(ViewerHost) - start;
        if (_panButton == MouseButton.Left && !_dragged && Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold)
            return;
        _dragged = true;
        _pdfWidthAtTop = false;
        var display = DisplayedImageSize(_zoom);
        _offset = ViewZoom.ClampPan(new DipVector(_dragOrigin.X + delta.X, _dragOrigin.Y + delta.Y), display, Viewport);
        _pan.X = _offset.X;
        _pan.Y = _offset.Y;
        UpdatePdfDetail();
    }

    private void OnViewerPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _panPointer || _dragStart is not { } start)
            return;
        if (e.InitialPressMouseButton != _panButton) return;
        var dragged = _dragged || _panButton == MouseButton.Middle || _quickMosaicMode;
        EndViewerPan();
        if (dragged)
            return;
        // A click toggles between fit and 1:1, keeping the clicked point under the pointer.
        if (_fitMode && Math.Abs(_zoom - 1) > 1e-9)
            ActualSize(AnchorAt(start));
        else
            FitToWindow();
    }

    private void OnViewerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_shownPath is null)
            return;
        e.Handled = true;
        if (_quickSelectionOrigin is not null || _dragStart is not null || !double.IsFinite(e.Delta.X) || !double.IsFinite(e.Delta.Y)) return;
        if ((!_quickMosaicMode && _preferences.Viewer.Wheel == 2 || e.Delta.X != 0 || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) && (e.KeyModifiers & CommandModifiers) == 0)
        {
            _zoomWheel = _wheel = 0;
            PanViewer(e.Delta.X * 48, e.Delta.Y * 48); return;
        }
        if (_quickMosaicMode || (e.KeyModifiers & CommandModifiers) != 0 || _preferences.Viewer.Wheel == 1)
        {
            // Touchpads send fractions of a notch; one zoom step per whole notch.
            _zoomWheel += e.Delta.Y;
            if (Math.Abs(_zoomWheel) < 1)
                return;
            var anchor = AnchorAt(e.GetPosition(ViewerHost));
            if (_zoomWheel > 0)
                ZoomIn(anchor);
            else
                ZoomOut(anchor);
            _zoomWheel = 0;
            return;
        }
        _wheel += e.Delta.Y;
        if (Math.Abs(_wheel) < 1)
            return;
        Step(_wheel > 0 ? NavigationStep.Previous : NavigationStep.Next);
        _wheel = 0;
    }

    private bool IsFullScreen => WindowState == WindowState.FullScreen;

    private void ToggleFullScreen()
    {
        if (IsFullScreen)
            WindowState = _stateBeforeFullScreen;
        else
        {
            _stateBeforeFullScreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
        UpdateChrome();
    }

    /// <summary>Full screen shows the image only; otherwise the tool bar and status bar follow their menu switches.</summary>
    private void UpdateChrome()
    {
        var full = IsFullScreen;
        if (!full) HideZoomHint();
        RestoreCursor();
        KeepSlideshowAwake();
        TitleBar.IsVisible = !full;
        UpdateMenuAutoHide();
        ToolBarHost.IsVisible = !full && _showToolBar;
        ImageInformationBar.IsVisible = !full && _showStatusBar;
        ApplyViewerBackground();
        ToolBarMenu.IsChecked = _showToolBar;
        StatusBarMenu.IsChecked = _showStatusBar;
        Loc.SetKey(FullScreenMenu, full ? "menu.view.exitFullScreen" : "menu.view.fullScreen");
        RefreshActionControls();
        UpdateResizeEdges();
        UpdateMetadataLayout();
        UpdateInformationTools();
        SyncThumbnails();
        UpdatePageHintDisplayMode();
    }

    private void ToggleToolBar()
    {
        _showToolBar = !_showToolBar;
        PreferencesChanged();
        UpdateChrome();
    }

    private void ToggleStatusBar()
    {
        _showStatusBar = !_showStatusBar;
        PreferencesChanged();
        UpdateChrome();
    }


    private void OnViewerContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_quickSelectionOrigin is not null) { CancelQuickSelection(); e.Handled = true; return; }
        // Fix one coordinate system/target for every nested canvas child and margin. Avalonia otherwise chooses
        // e.Source as the placement target, whose size/transform can change independently of the pointer.
        var source = e.Source as Visual;
        if (source?.FindAncestorOfType<TextBox>(includeSelf: true) is not null
            || source?.FindAncestorOfType<SelectableTextBlock>(includeSelf: true) is not null) return;
        var serial = ++_contextRequestSerial;
        e.Handled = true;
        // The empty start screen has nothing to act on, so it offers no right-click menu (user instruction 2026-10-13).
        if (!HasImage)
        {
            ViewerContextMenu.Close();
            return;
        }
        var pointer = e.TryGetPosition(this, out var position);
        void Open()
        {
            if (serial != _contextRequestSerial || !IsVisible) return;
            ViewerContextMenu.PlacementTarget = pointer ? this : ViewerHost;
            ViewerContextMenu.Placement = pointer ? PlacementMode.AnchorAndGravity : PlacementMode.Bottom;
            // A zero-area Rect is intersected as empty by the native popup positioner, losing X/Y and snapping
            // to the owner's origin. TopLeft anchoring keeps this nonempty 1-DIP rect at the exact pointer.
            ViewerContextMenu.PlacementRect = pointer ? new Rect(position, new Size(1, 1)) : null;
            OnViewerContextMenuOpening(this, new System.ComponentModel.CancelEventArgs()); // Open(control) skips Opening
            ViewerContextMenu.Open(ViewerHost);
        }
        if (ViewerContextMenu.IsOpen)
        {
            ViewerContextMenu.Close();
            Dispatcher.UIThread.Post(Open); // wait for the old native popup to close before using the new anchor
        }
        else Open();
    }

    // The right-click menu mirrors the menu bar's state each time it opens.
    private void OnViewerContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        RefreshActionControls();
        Loc.SetKey(ContextFullScreenMenu, Loc.GetKey(FullScreenMenu));
    }

}
