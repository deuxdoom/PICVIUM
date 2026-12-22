using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.Core.Imaging;
using Picvium.Core.Viewing;
using Picvium.App.Localization;

namespace Picvium.App;

internal partial class EditorWindow
{
    private readonly TranslateTransform _editorPan = new();
    private readonly Cursor _editorHandCursor = new(StandardCursorType.Hand), _editorCrossCursor = new(StandardCursorType.Cross);
    private bool _editorFit = true;
    private double _editorZoom = 1;
    private DipVector _editorOffset, _editorDragOrigin;
    private Point? _editorDragStart;
    private IPointer? _editorPointer;
    private Action? _cancelEditorGesture;
    private double _editorWheel;
    private static KeyModifiers EditorCommandModifiers =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
    private ImagePixelSize _editorViewSize;
    private DipSize EditorViewportSize => new(EditorViewport.Bounds.Width, EditorViewport.Bounds.Height);
    private double EditorFitZoom => (_draftPreview ?? _basis) is not { } frame ? 1 : ViewFit.FitZoom(frame.ImageSize, EditorViewportSize, RenderScaling, false);

    private void UpdateEditorPanel()
    {
        var visible = EditorPanelToggle.IsChecked == true;
        var restoreFocus = !visible && EditorSidebar.IsKeyboardFocusWithin;
        EditorSidebar.Width = Bounds.Width < 900 ? 260 : 280;
        EditorSidebar.IsVisible = visible;
        var key = visible ? "editor.hideTools" : "editor.showTools";
        Loc.SetTip(EditorPanelToggle, key); Loc.SetName(EditorPanelToggle, key);
        if (restoreFocus) EditorPanelToggle.Focus();
        // Keep controls, tentative edits and source-pixel selections alive while only reclaiming canvas space.
        LayoutEditorImage();
    }

    private void InitializeEditorView()
    {
        EditorImageSurface.RenderTransform = _editorPan;
        var drawing = new DrawingGroup();
        GeometryDrawing Square(string key, Rect area)
        {
            var square = new GeometryDrawing { Geometry = new RectangleGeometry(area) };
            square.Bind(GeometryDrawing.BrushProperty, this.GetResourceObservable(key));
            return square;
        }
        drawing.Children.Add(Square("EditorCheckerBackground", new Rect(0, 0, 16, 16)));
        drawing.Children.Add(Square("EditorCheckerTile", new Rect(0, 0, 8, 8)));
        drawing.Children.Add(Square("EditorCheckerTile", new Rect(8, 8, 8, 8)));
        EditorImageSurface.Background = new DrawingBrush { Drawing = drawing, TileMode = TileMode.Tile,
            DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute), Stretch = Stretch.None };
        EditorViewport.Focusable = true;
        EditorViewport.SizeChanged += (_, _) => CancelEditorGesture();
        Closed += (_, _) => { _editorHandCursor.Dispose(); _editorCrossCursor.Dispose(); };
        Deactivated += (_, _) => { CancelEditorGesture(); _editorWheel = 0; };
        EditorViewport.PointerWheelChanged += (_, e) =>
        {
            e.Handled = true;
            if (!Ready || _comparing || _editorPointer is not null || !double.IsFinite(e.Delta.X) || !double.IsFinite(e.Delta.Y)) return;
            if ((e.Delta.X != 0 || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) && (e.KeyModifiers & EditorCommandModifiers) == 0)
            {
                _editorWheel = 0;
                _editorOffset = new(_editorOffset.X + e.Delta.X * 48, _editorOffset.Y + e.Delta.Y * 48);
                LayoutEditorImage();
                return;
            }
            _editorWheel += e.Delta.Y;
            if (Math.Abs(_editorWheel) < 1) return;
            var at = e.GetPosition(EditorViewport);
            SetEditorZoom(_editorWheel > 0 ? ViewZoom.In(_editorZoom) : ViewZoom.Out(_editorZoom, EditorFitZoom),
                new(at.X - EditorViewport.Bounds.Width / 2, at.Y - EditorViewport.Bounds.Height / 2));
            _editorWheel = 0;
        };
        EditorViewport.PointerPressed += (_, e) =>
        {
            if (_editorPointer is not null || !Ready || _comparing) { e.Handled = true; return; }
            EditorViewport.Focus();
            var buttons = e.GetCurrentPoint(EditorViewport).Properties;
            if (!(buttons.IsMiddleButtonPressed || buttons.IsLeftButtonPressed && !SelectionActive && !LocalActive && !DecorationPointerActive)) return;
            _editorDragStart = e.GetPosition(EditorViewport); _editorDragOrigin = _editorOffset;
            CaptureEditorGesture(e, () =>
            {
                _editorDragStart = null;
                _editorOffset = _editorDragOrigin;
                LayoutEditorImage();
            });
            LayoutEditorImage();
        };
        EditorViewport.PointerMoved += (_, e) =>
        {
            if (_editorPointer is not null && e.Pointer != _editorPointer) { e.Handled = true; return; }
            if (_editorDragStart is not { } start || !Ready) return;
            var delta = e.GetPosition(EditorViewport) - start;
            _editorOffset = new(_editorDragOrigin.X + delta.X, _editorDragOrigin.Y + delta.Y);
            LayoutEditorImage(); e.Handled = true;
        };
        EditorViewport.PointerReleased += (_, e) =>
        {
            if (e.Pointer != _editorPointer) { e.Handled = true; return; }
            if (_editorDragStart is not { } start) return;
            var delta = e.GetPosition(EditorViewport) - start;
            _editorOffset = new(_editorDragOrigin.X + delta.X, _editorDragOrigin.Y + delta.Y);
            _editorDragStart = null; ReleaseEditorGesture(); LayoutEditorImage(); e.Handled = true;
        };
        EditorViewport.PointerCaptureLost += (_, e) => { if (e.Pointer == _editorPointer) CancelEditorGesture(); };
    }

    // Panning and editing use the same viewport. Only the owner of the active drag may release capture.
    private void CaptureEditorGesture(PointerPressedEventArgs e, Action cancel)
    {
        _editorPointer = e.Pointer; _cancelEditorGesture = cancel;
        e.Handled = true; e.Pointer.Capture(EditorViewport);
    }

    private void ReleaseEditorGesture()
    {
        var pointer = _editorPointer;
        _editorPointer = null; _cancelEditorGesture = null;
        if (pointer?.Captured == EditorViewport) pointer.Capture(null);
    }

    private bool CancelEditorGesture()
    {
        if (_cancelEditorGesture is not { } cancel) return false;
        ReleaseEditorGesture(); cancel();
        return true;
    }

    private void LayoutEditorImage()
    {
        var edited = _draftPreview ?? _basis;
        var frame = _comparing ? _before : edited;
        if (frame is null || _basis is null || _closed) return;
        if (_editorViewSize != edited!.ImageSize)
        { _editorViewSize = edited.ImageSize; StartEditorView(); }
        var compareGeometry = _comparing && frame.ImageSize != edited.ImageSize;
        var zoom = _editorFit || compareGeometry
            ? ViewFit.FitZoom(frame.ImageSize, EditorViewportSize, RenderScaling, false) : _editorZoom;
        zoom = Math.Max(0.000001, zoom);
        var display = ViewFit.DisplaySize(frame.ImageSize, zoom, RenderScaling);
        var offset = ViewZoom.ClampPan(compareGeometry ? default : _editorOffset, display, EditorViewportSize);
        if (!_comparing) { _editorZoom = zoom; _editorOffset = offset; }
        _editorPan.X = offset.X; _editorPan.Y = offset.Y;
        EditorImageSurface.Width = EditorImage.Width = display.Width;
        EditorImageSurface.Height = EditorImage.Height = display.Height;
        // The display proxy remains bounded. Zoom never changes the export source or resize filter.
        RenderOptions.SetBitmapInterpolationMode(EditorImage, zoom >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality);
        EditorDimensions.Text = $"{frame.ImageSize.Width:N0} × {frame.ImageSize.Height:N0} px · {zoom * 100:0.#}%";
        var pannable = display.Width > EditorViewport.Bounds.Width + 0.5 || display.Height > EditorViewport.Bounds.Height + 0.5;
        EditorViewport.Cursor = _editorDragStart is null && (SelectionActive || LocalActive || DecorationPointerActive)
            ? _editorCrossCursor : pannable ? _editorHandCursor : Cursor.Default;
        UpdateEditorCropOverlay(); UpdateEditorStraightenGrid(); UpdateEditorLocalOverlay(); UpdateEditorViewButtons();
    }

    private void SetEditorZoom(double zoom, DipVector anchor = default)
    {
        if (!Ready || _comparing || _editorPointer is not null) return;
        zoom = Math.Clamp(zoom, Math.Min(ViewZoom.Steps[0], EditorFitZoom), ViewZoom.Maximum);
        if (Math.Abs(zoom - _editorZoom) < 1e-9) return;
        var size = (_draftPreview ?? _basis)!.ImageSize;
        var before = ViewFit.DisplaySize(size, _editorZoom, RenderScaling);
        var after = ViewFit.DisplaySize(size, zoom, RenderScaling);
        _editorOffset = ViewZoom.ZoomAt(_editorOffset, anchor, before, after);
        _editorZoom = zoom; _editorFit = false; LayoutEditorImage();
    }

    private void UpdateEditorViewButtons()
    {
        var ready = Ready && !_comparing;
        EditorZoomInButton.IsEnabled = ready && _editorZoom < ViewZoom.Maximum;
        EditorZoomOutButton.IsEnabled = ready && _editorZoom > EditorFitZoom + 1e-9;
        EditorFitButton.IsEnabled = ready && !_editorFit;
        EditorActualSizeButton.IsEnabled = ready && Math.Abs(_editorZoom - 1) > 1e-9;
    }

    private void OnEditorZoomIn(object? sender, RoutedEventArgs e) => SetEditorZoom(ViewZoom.In(_editorZoom));
    private void OnEditorZoomOut(object? sender, RoutedEventArgs e) => SetEditorZoom(ViewZoom.Out(_editorZoom, EditorFitZoom));
    private void OnEditorActualSize(object? sender, RoutedEventArgs e) => SetEditorZoom(1);
    private void OnEditorFit(object? sender, RoutedEventArgs e)
    { if (!Ready || _comparing || _editorPointer is not null) return; _editorFit = true; _editorOffset = default; LayoutEditorImage(); }

    private bool HandleEditorViewKey(KeyEventArgs e)
    {
        var source = e.Source as Visual;
        var modifiers = e.KeyModifiers & ~EditorCommandModifiers;
        if (modifiers != KeyModifiers.None && !(modifiers == KeyModifiers.Shift && e.Key == Key.OemPlus)
            || source?.FindAncestorOfType<TextBox>(true) is not null
            || source?.FindAncestorOfType<ComboBox>(true) is not null) return false;
        switch (e.Key)
        {
            case Key.D0 or Key.NumPad0: OnEditorFit(null, e); return true;
            case Key.D1 or Key.NumPad1: SetEditorZoom(1); return true;
            case Key.OemPlus or Key.Add: OnEditorZoomIn(null, e); return true;
            case Key.OemMinus or Key.Subtract: OnEditorZoomOut(null, e); return true;
            default: return false;
        }
    }
}
