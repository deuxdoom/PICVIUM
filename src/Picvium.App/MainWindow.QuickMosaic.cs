using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Picvium.Core.Editing;
using PixelRect = Picvium.Core.Imaging.PixelRect;

namespace Picvium.App;

public partial class MainWindow
{
    private PixelRect? _quickSelection;
    private Point? _quickSelectionOrigin;
    private Point _quickSelectionStart;
    private IPointer? _quickSelectionPointer;
    private Canvas _quickSelectionLayer = null!;
    private Rectangle _quickSelectionBox = null!;
    private Cursor _quickCrosshair = null!;

    private void InitializeQuickMosaicSelection()
    {
        _quickCrosshair = new Cursor(StandardCursorType.Cross);
        _quickSelectionBox = new Rectangle { StrokeThickness = 1.5, Fill = new SolidColorBrush(Color.Parse("#1800C8FF")) };
        _quickSelectionBox.Bind(Shape.StrokeProperty, this.GetResourceObservable("AccentText"));
        _quickSelectionLayer = new Canvas { Name = "QuickMosaicSelection", IsHitTestVisible = false, IsVisible = false,
            Children = { _quickSelectionBox } };
        ((Panel)ViewerHost.Child!).Children.Add(_quickSelectionLayer);
        Viewer.LayoutUpdated += (_, _) => UpdateQuickSelectionOverlay();
        _pan.PropertyChanged += (_, _) => UpdateQuickSelectionOverlay();
        ViewerHost.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!_quickMosaicMode || e.Pointer.Type == PointerType.Touch
                || !e.GetCurrentPoint(ViewerHost).Properties.IsLeftButtonPressed) return;
            // Never let a click on the margin or during a render fall through to fit/actual-size.
            e.Handled = true;
            if (!CanEdit || _dragStart is not null || Viewer.Bounds.Width <= 0 || Viewer.Bounds.Height <= 0) return;
            var point = QuickImagePoint(e.GetPosition(ViewerHost));
            if (point.X < 0 || point.Y < 0 || point.X >= _imageSize.Width || point.Y >= _imageSize.Height) return;
            ViewerHost.Focus();
            _quickSelectionOrigin = point; _quickSelection = null; _quickSelectionPointer = e.Pointer;
            _quickSelectionStart = e.GetPosition(ViewerHost);
            e.Pointer.Capture(ViewerHost); UpdateQuickControls();
        }, RoutingStrategies.Tunnel);
        ViewerHost.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (e.Pointer != _quickSelectionPointer) return;
            UpdateQuickDrag(e.GetPosition(ViewerHost)); e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ViewerHost.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer != _quickSelectionPointer || e.InitialPressMouseButton != MouseButton.Left) return;
            UpdateQuickDrag(e.GetPosition(ViewerHost));
            EndQuickSelection(); e.Handled = true;
            // Like the editor's region tools, releasing the drag applies the mosaic at the current strength
            // (user request 2026-11-05); the file changes only when the edit is saved.
            if (_quickSelection is not null) _ = ApplyQuickMosaicAsync();
            else { UpdateQuickControls(); UpdateFileTitle(); }
        }, RoutingStrategies.Tunnel);
        ViewerHost.PointerCaptureLost += (_, e) => { if (e.Pointer == _quickSelectionPointer) CancelQuickSelection(); };
        Deactivated += (_, _) => CancelQuickSelection();
        ViewerHost.SizeChanged += (_, _) => CancelQuickSelection();
        Closed += (_, _) => { Viewer.Cursor = ViewerHost.Cursor = Cursor.Default; _quickCrosshair.Dispose(); };
    }

    private void UpdateQuickDrag(Point position)
    {
        if (_quickSelectionOrigin is not { } origin) return;
        _quickSelection = RegionDrag.Moved(_quickSelectionStart, position)
            ? RegionDrag.Area(origin, QuickImagePoint(position), _imageSize) : null;
        UpdateQuickSelectionOverlay();
    }

    private void CancelQuickSelection()
    {
        if (_quickSelectionOrigin is null) return;
        _quickSelection = null;
        EndQuickSelection();
        if (!_windowClosed) UpdateQuickControls();
    }

    private Point QuickImagePoint(Point position)
    {
        var origin = Viewer.TranslatePoint(default, ViewerHost) ?? default;
        return new((position.X - origin.X) * _imageSize.Width / Viewer.Bounds.Width,
            (position.Y - origin.Y) * _imageSize.Height / Viewer.Bounds.Height);
    }

    private void UpdateQuickSelectionOverlay()
    {
        if (_quickSelectionLayer is null) return;
        _quickSelectionLayer.IsVisible = _quickMosaicMode && _quickSelection is not null;
        if (_quickSelection is not { } area) return;
        var origin = Viewer.TranslatePoint(default, ViewerHost) ?? default;
        Canvas.SetLeft(_quickSelectionBox, origin.X + area.X * Viewer.Bounds.Width / _imageSize.Width);
        Canvas.SetTop(_quickSelectionBox, origin.Y + area.Y * Viewer.Bounds.Height / _imageSize.Height);
        _quickSelectionBox.Width = area.Width * Viewer.Bounds.Width / _imageSize.Width;
        _quickSelectionBox.Height = area.Height * Viewer.Bounds.Height / _imageSize.Height;
    }

    private void EndQuickSelection()
    {
        _quickSelectionOrigin = null;
        var pointer = _quickSelectionPointer; _quickSelectionPointer = null;
        if (pointer?.Captured == ViewerHost) pointer.Capture(null);
    }

    private bool HandleQuickKey(KeyEventArgs e)
    {
        if (_quickSelectionOrigin is not null)
        {
            if (e.Key == Key.Escape || _actionGestures["quick.undo"].Any(gesture => gesture.Matches(e))) CancelQuickSelection();
            return true;
        }
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || !ViewerOwnsKey(e)) return false;
        if (_quickBusy) { _quickRequest?.Cancel(); return true; }
        if (_quickSession is null || IsFullScreen) return false;
        _ = ConfirmQuickTransitionAsync();
        return true;
    }
}
