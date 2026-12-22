using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Picvium.App;

public partial class MainWindow
{
    private bool _autoHideMenu, _menuRevealed, _menuKeyboardReveal;
    private IDisposable? _menuDismissal;
    private Avalonia.Point? _menuPointerPoint;
    private bool MenuPopupOpen => MainMenu.Items.OfType<MenuItem>().Any(item => item.IsVisible && item.IsSubMenuOpen);

    private bool MenuPointerInside()
    {
        if (_menuPointerPoint is not { } point || MenuBarHost.TranslatePoint(default, this) is not { } origin) return MenuBarHost.IsPointerOver;
        return point.X >= origin.X && point.X < origin.X + MenuBarHost.Bounds.Width
            && point.Y >= origin.Y && point.Y < origin.Y + MenuBarHost.Bounds.Height;
    }

    private void InitializeMenuAutoHide()
    {
        MenuRevealStrip.PointerEntered += (_, _) => RevealAutoHiddenMenu(false);
        MenuBarHost.PointerEntered += (_, _) => { _menuDismissal?.Dispose(); _menuDismissal = null; };
        MenuBarHost.PointerExited += (_, _) => ScheduleMenuHide();
        MainMenu.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != nameof(Menu.IsOpen)) return;
            if (!MainMenu.IsOpen) { _menuPointerPoint = null; _menuKeyboardReveal = false; ScheduleMenuHide(); }
        };
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            _menuPointerPoint = e.GetPosition(this);
            if (!_autoHideMenu || !_menuRevealed || _menuKeyboardReveal || MenuPopupOpen || IsFullScreen) return;
            var point = e.GetPosition(MenuBarHost);
            if (point.X >= 0 && point.X < MenuBarHost.Bounds.Width && point.Y >= 0 && point.Y < MenuBarHost.Bounds.Height)
            { _menuDismissal?.Dispose(); _menuDismissal = null; }
            else ScheduleMenuHide();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, this)) return;
            _menuPointerPoint = null;
            if (!MainMenu.IsOpen && !_menuKeyboardReveal) { _menuRevealed = false; UpdateMenuAutoHide(); }
        };
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _menuKeyboardReveal = false;
            if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<MenuItem>(includeSelf: true) is not null) return;
            ScheduleMenuHide();
        }, RoutingStrategies.Tunnel);
        Closed += (_, _) => { _menuDismissal?.Dispose(); _menuDismissal = null; };
    }

    private void ToggleMenuAutoHide()
    {
        _autoHideMenu = !_autoHideMenu;
        _menuRevealed = _menuKeyboardReveal = false;
        PreferencesChanged(); UpdateMenuAutoHide(); RefreshActionControls();
    }

    private void UpdateMenuAutoHide()
    {
        MenuBarHost.IsVisible = !IsFullScreen && (!_autoHideMenu || _menuRevealed || MainMenu.IsOpen);
        MenuRevealStrip.IsVisible = !IsFullScreen && _autoHideMenu && !MenuBarHost.IsVisible;
        if (!MenuBarHost.IsVisible && FocusManager?.GetFocusedElement() is MenuItem) ViewerHost.Focus();
    }

    private void RevealAutoHiddenMenu(bool keyboard)
    {
        if (!_autoHideMenu || IsFullScreen || _windowClosed) return;
        _menuDismissal?.Dispose(); _menuDismissal = null;
        _menuRevealed = true; _menuKeyboardReveal |= keyboard;
        UpdateMenuAutoHide();
    }

    private void ScheduleMenuHide()
    {
        if (_menuDismissal is not null) return;
        if (!_autoHideMenu || !_menuRevealed || _windowClosed) return;
        _menuDismissal = DispatcherTimer.RunOnce(() =>
        {
            _menuDismissal = null;
            if (_windowClosed || MenuPopupOpen || MenuPointerInside() || _menuKeyboardReveal) return;
            _menuRevealed = false; MainMenu.Close(); UpdateMenuAutoHide();
        }, TimeSpan.FromMilliseconds(250));
    }

    private bool HandleMenuRevealKey(KeyEventArgs e)
    {
        if (!_autoHideMenu || IsFullScreen || _windowClosed) return false;
        if (e.Key == Key.Escape && _menuRevealed && !MenuPopupOpen)
        {
            _menuRevealed = _menuKeyboardReveal = false; MainMenu.Close(); UpdateMenuAutoHide(); ViewerHost.Focus(); return true;
        }
        if (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.None)
        {
            if (_menuRevealed && !MenuPopupOpen)
            { _menuRevealed = _menuKeyboardReveal = false; MainMenu.Close(); UpdateMenuAutoHide(); ViewerHost.Focus(); }
            else { RevealAutoHiddenMenu(true); FileMenu.Focus(); }
            return true;
        }
        if (e.Key is Key.LeftAlt or Key.RightAlt && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
        { RevealAutoHiddenMenu(true); return false; }
        if (e.KeyModifiers != KeyModifiers.Alt) return false;
        RevealAutoHiddenMenu(true);
        foreach (var menu in MainMenu.Items.OfType<MenuItem>())
        {
            if (!menu.IsVisible || !menu.IsEnabled) continue;
            var header = menu.Header?.ToString() ?? ""; var marker = header.IndexOf('_');
            if (marker < 0 || marker + 1 >= header.Length
                || !Enum.TryParse<Key>(char.ToUpperInvariant(header[marker + 1]).ToString(), out var key) || key != e.Key) continue;
            menu.Focus(); menu.IsSubMenuOpen = true; return true;
        }
        return false;
    }
}
