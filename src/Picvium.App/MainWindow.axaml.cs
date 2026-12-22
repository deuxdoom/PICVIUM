using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Picvium.App.Platform;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow : Window
{
    private bool _customChrome;

    private static KeyModifiers CommandModifiers
        => Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    public MainWindow()
    {
        InitializeComponent();
        var commandModifiers = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        OpenMenu.InputGesture = new KeyGesture(Key.O, commandModifiers);
        OpenFolderMenu.InputGesture = new KeyGesture(Key.O, commandModifiers | KeyModifiers.Shift);
        SaveAsMenu.InputGesture = new KeyGesture(Key.S, commandModifiers);
        CopyImageMenu.InputGesture = new KeyGesture(Key.C, commandModifiers);
        // Esc closes the viewer as in ACDSee Quick View and FastStone; the OS close shortcut keeps working too.
        ExitMenu.InputGesture = new KeyGesture(Key.Escape);
        SetCustomChrome(WindowChromePolicy.SupportsCustomChrome);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        TitleBar.PointerPressed += OnTitleBarPointerPressed;
        InitializeViewer();
        InitializeActions();
        InitializeLanguages();
        InitializeToolbar();
        InitializeIconThemes();
        InitializeSettings();
        InitializeMenuAutoHide();
        InitializePlacement();
        // OS chrome is a silent fallback only (unsupported platform or failed extension); there is no user toggle.
        Opened += (_, _) =>
        {
            if (_customChrome && !IsExtendedIntoWindowDecorations)
                SetCustomChrome(false);
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                UpdateMaximizeButton();
                UpdateChrome();
            }
        };
    }

    private void SetCustomChrome(bool preferred)
    {
        _customChrome = preferred && WindowChromePolicy.SupportsCustomChrome;
        // Full preserves native system menu, caption flags and resize/snap behavior.
        WindowDecorations = WindowDecorations.Full;
        WindowDecorationsTheme = _customChrome ? (ControlTheme?)Resources["PicviumChrome"] : null;
        ExtendClientAreaTitleBarHeightHint = _customChrome ? 40 : -1;
        ExtendClientAreaToDecorationsHint = _customChrome;
        CaptionButtons.IsVisible = _customChrome;
        Avalonia.Controls.Chrome.WindowDecorationProperties.SetElementRole(TitleBar,
            _customChrome ? WindowDecorationsElementRole.TitleBar : WindowDecorationsElementRole.User);
        UpdateResizeEdges();
    }

    private void UpdateMaximizeButton()
    {
        var maximized = WindowState == WindowState.Maximized;
        var label = maximized ? "chrome.restore" : "chrome.maximize";
        Loc.SetName(MaximizeButton, label);
        Loc.SetTip(MaximizeButton, label);
        MaximizeIcon.Data = (Geometry?)Application.Current!.FindResource(
            maximized ? "WindowRestoreGeometry" : "WindowMaximizeGeometry");
        UpdateResizeEdges();
    }

    private void UpdateResizeEdges() => ResizeEdges.IsVisible = _customChrome && WindowState == WindowState.Normal;

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Alt && WindowChromePolicy.SupportsCustomChrome)
        {
            e.Handled = true;
            WindowsSystemMenu.Show(this, this.PointToScreen(new Point(16, 40)));
        }
        else if (HandleMenuRevealKey(e) || HandleQuickKey(e) || HandleActionKey(e))
            e.Handled = true;
    }

    // Avalonia consumes the non-client right click, so the native caption menu never opens by itself.
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_customChrome || !e.GetCurrentPoint(this).Properties.IsRightButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;
        e.Handled = true;
        WindowsSystemMenu.Show(this, this.PointToScreen(e.GetPosition(this)));
    }

    private void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestore(object? sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
