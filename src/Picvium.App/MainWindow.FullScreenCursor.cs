using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Picvium.App;

// Full screen shows the image only, so an idle mouse pointer is hidden and returns with the next real movement.
public partial class MainWindow
{
    private readonly DispatcherTimer _cursorIdle = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private Cursor? _noCursor;
    private bool _cursorHidden;
    private Point? _cursorPosition;

    private void InitializeFullScreenCursor()
    {
        _cursorIdle.Tick += (_, _) => HideIdleCursor();
        ViewerHost.AddHandler(PointerMovedEvent, (_, e) =>
        {
            // The system repeats a move at the same place when a window or cursor changes below a resting pointer.
            var position = e.GetPosition(this);
            if (e.Pointer.Type == PointerType.Touch || position == _cursorPosition) return;
            _cursorPosition = position;
            RestoreCursor();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        ViewerHost.AddHandler(PointerPressedEvent, (_, _) => RestoreCursor(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Activated += (_, _) => RestoreCursor();
        Deactivated += (_, _) => RestoreCursor();
        Closed += (_, _) => { _cursorIdle.Stop(); _noCursor?.Dispose(); _noCursor = null; };
    }

    private bool CursorMayHide => IsFullScreen && IsActive && _shownPath is not null && !_quickMosaicMode && _dragStart is null
        && _quickSelectionOrigin is null && !AnyCommandMenuOpen && !_pickerOpen && !OwnedWindows.Any();

    internal void HideIdleCursor()
    {
        if (_windowClosed || !IsFullScreen) { _cursorIdle.Stop(); return; }
        if (!CursorMayHide) return; // keep waiting: a menu or a drag ends without another move
        _cursorIdle.Stop();
        _cursorHidden = true;
        UpdateViewerCursor();
    }

    /// <summary>Shows the pointer again and starts the idle time over; outside full screen it never hides.</summary>
    private void RestoreCursor()
    {
        _cursorIdle.Stop();
        if (_windowClosed) return;
        if (_cursorHidden)
        {
            _cursorHidden = false;
            UpdateViewerCursor();
        }
        if (IsFullScreen) _cursorIdle.Start();
    }
}
