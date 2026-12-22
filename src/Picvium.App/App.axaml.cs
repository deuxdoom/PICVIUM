using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Picvium.App.Diagnostics;
using Picvium.App.Localization;
using Picvium.App.Platform;

namespace Picvium.App;

public partial class App : Application
{
    public override void Initialize()
    {
        Program.Diagnostics?.AttachDispatcher(Dispatcher.UIThread);
        AvaloniaXamlLoader.Load(this);
        Resources[UiFonts.ResourceKey] = FontFamily.Default;
        // Text keeps its designed outlines (no hinting) in every window, menu and tooltip (user instruction 2026-10-13).
        Control.LoadedEvent.AddClassHandler<TopLevel>((root, _) => UiFonts.DisableHinting(root));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var preferences = window.EnableRuntimePreferences();
            // A file or folder given on the command line (e.g. "Open with" from the file manager).
            if (desktop.Args is [var path, ..])
                window.OpenWhenShown(path);
            if (Program.InstanceBroker is { IsPrimary: true } broker) _ = HandleExternalRequestsAsync(broker, window);
            _ = ShowWhenPreferencesReadyAsync(desktop, window, preferences);
        }

        base.OnFrameworkInitializationCompleted();
    }

    // The saved placement is applied before the first frame so the window does not jump after it appears.
    // Slow storage never keeps the window hidden for long; a late load still applies the placement.
    private static async Task ShowWhenPreferencesReadyAsync(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window, Task preferences)
    {
        await Task.WhenAny(preferences, Task.Delay(TimeSpan.FromSeconds(2)));
        desktop.MainWindow = window;
        window.Show();
        if (Program.Diagnostics is { } diagnostics) _ = ShowCrashNoticeWhenReadyAsync(window, preferences, diagnostics);
        _ = window.StartUpdateServicesAsync();
    }

    private static async Task ShowCrashNoticeWhenReadyAsync(MainWindow window, Task preferences, CrashDiagnostics diagnostics)
    {
        await preferences;
        await CrashNotice.ShowPreviousCrashAsync(window, diagnostics);
    }

    private static async Task HandleExternalRequestsAsync(SingleInstanceBroker broker, MainWindow window)
    {
        try
        {
            await foreach (var path in broker.ReadRequestsAsync().ConfigureAwait(false))
                await Dispatcher.UIThread.InvokeAsync(() => window.OpenExternalAsync(path));
        }
        catch (OperationCanceledException) { }
    }
}
