using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Picvium.Core.Settings;
using Picvium.Core.Viewing;

namespace Picvium.App;

public partial class MainWindow
{
    private WindowBounds? _normalWindowBounds;
    private WindowState _lastPersistentWindowState = WindowState.Normal;
    private bool _placementReady, _placementRestoring, _placementCapturePending;

    private void InitializePlacement()
    {
        Opened += (_, _) => SchedulePlacementCapture();
        PositionChanged += (_, _) => SchedulePlacementCapture();
        SizeChanged += (_, _) => SchedulePlacementCapture();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            if (WindowState is WindowState.Normal or WindowState.Maximized) _lastPersistentWindowState = WindowState;
            SchedulePlacementCapture();
        };
    }

    private static ScreenArea Area(Screen screen)
    {
        var a = screen.WorkingArea;
        return new(a.X, a.Y, a.Width, a.Height, screen.Scaling, screen.IsPrimary, screen.DisplayName);
    }

    private void RestoreWindowPlacement(WindowSettings settings)
    {
        _placementRestoring = true;
        try
        {
            // A file-less launch uses the compact empty-window height even after a tall viewer session.
            // Preserve the saved width/position and normal geometry for a startup file/folder request.
            var saved = settings.NormalBounds;
            if (_externalRequest == 0 && !HasImage && saved is { Height: > 720 })
                saved = saved with { Height = 720 };
            if (WindowPlacement.Restore(saved, Screens.All.Select(Area)) is { } bounds)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                WindowState = WindowState.Normal;
                // Small work areas may be smaller than the normal UI minimum (remote/rotated/high-DPI display);
                // the minimum is only lowered, never below the restore model's 64 DIP floor.
                MinWidth = Math.Clamp(bounds.ScreenWidth / bounds.Scaling - 16, 64, MinWidth);
                MinHeight = Math.Clamp(bounds.ScreenHeight / bounds.Scaling - 40, 64, MinHeight);
                Position = new PixelPoint(bounds.X, bounds.Y);
                Width = bounds.Width; Height = bounds.Height;
                // A shown window resizes in its next layout pass; apply it now so a following maximize
                // keeps this geometry as the OS normal (restore) rectangle.
                if (IsVisible) UpdateLayout();
                _normalWindowBounds = bounds;
            }
            else _normalWindowBounds = null;
            if (settings.Maximized) WindowState = WindowState.Maximized;
            _lastPersistentWindowState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        }
        finally { _placementRestoring = false; _placementReady = true; }
        SchedulePlacementCapture();
    }

    private void SchedulePlacementCapture()
    {
        if (!_placementReady || _placementRestoring || _placementCapturePending || _windowClosed) return;
        _placementCapturePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _placementCapturePending = false;
            CaptureNormalWindowBounds();
        }, DispatcherPriority.Background);
    }

    private void CaptureNormalWindowBounds()
    {
        if (!_placementReady || _placementRestoring || _windowClosed || !IsVisible || WindowState != WindowState.Normal) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        // A parked or hidden window (e.g. a minimized Win32 window at -32000) must not replace the last real geometry.
        var frame = new PixelRect(Position, PixelSize.FromSize(ClientSize, DesktopScaling));
        if (!frame.Intersects(screen.Bounds)) return;
        var area = Area(screen);
        var bounds = new WindowBounds
        {
            X = Position.X, Y = Position.Y, Width = ClientSize.Width, Height = ClientSize.Height, Scaling = DesktopScaling,
            ScreenX = area.X, ScreenY = area.Y, ScreenWidth = area.Width, ScreenHeight = area.Height, ScreenName = area.Name,
            Extra = _normalWindowBounds?.Extra ?? _preferences.Window.NormalBounds?.Extra,
        };
        if (WindowPlacement.IsValid(bounds)) _normalWindowBounds = bounds;
    }

    private void CaptureWindowPreferences()
    {
        if (!_placementReady) return;
        CaptureNormalWindowBounds();
        var window = _preferences.Window with { NormalBounds = _normalWindowBounds, Maximized = _lastPersistentWindowState == WindowState.Maximized };
        if (window == _preferences.Window) return;
        _preferences = _preferences with { Window = window };
        _preferencesDirty = true;
    }
}
