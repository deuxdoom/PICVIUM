using Avalonia;
using Picvium.App.Diagnostics;
using Picvium.App.Platform;
using Picvium.Imaging.Platform;

namespace Picvium.App;

internal static class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    internal static SingleInstanceBroker? InstanceBroker { get; private set; }
    internal static CrashDiagnostics? Diagnostics { get; private set; }
    // Keep the handle for the entire process lifetime, including shutdown/disposal.
    private static Mutex? _installationMutex;
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [WindowsUpdateHost.Argument, var plan])
        {
            Environment.ExitCode = WindowsUpdateHost.RunHelperAsync(plan).GetAwaiter().GetResult();
            return;
        }
        // AI upscale GPU check (D-075): runs as a child process so a broken Vulkan driver cannot take the viewer down.
        if (args is [VulkanProbe.Argument])
        {
            Environment.ExitCode = VulkanProbe.Run();
            return;
        }
        if (args is ["--prune-installed-package", var previousManifest, var preservedList, var expectedHash])
        {
            Environment.ExitCode = WindowsInstallation.PrunePreviousPackage(previousManifest, preservedList, expectedHash);
            return;
        }
        NativeLibraryFolder.Register();
        if (args is ["--remove-user-data"])
        {
            Environment.ExitCode = UserDataCleanup.Execute();
            return;
        }
        if (args is ["--register-installation"] or ["--unregister-installation"])
        {
            Environment.ExitCode = WindowsInstallation.RegisterAssociations(args[0] == "--unregister-installation");
            return;
        }
        using var log = LocalLog.Start(RuntimePaths.Resolve(AppContext.BaseDirectory).LogsDirectory);
        using var diagnostics = new CrashDiagnostics(log);
        Diagnostics = diagnostics;
        try
        {
            RuntimePaths.ConfigureProcessStorage(AppContext.BaseDirectory);
            if (WindowsInstallation.IsInstalled(Environment.ProcessPath))
                _installationMutex = new Mutex(false, WindowsInstallation.MutexName);
            try { InstanceBroker = new SingleInstanceBroker(AppContext.BaseDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            { System.Diagnostics.Trace.TraceWarning($"Instance activation unavailable: {ex.GetType().Name}"); }
            if (InstanceBroker is { IsPrimary: false } secondary && secondary.ForwardAsync(args.FirstOrDefault()).GetAwaiter().GetResult()) return;
            using var lifetime = new CancellationTokenSource();
            _ = RunMaintenanceAsync(lifetime.Token);
            try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
            finally { lifetime.Cancel(); }
        }
        catch (Exception ex) { diagnostics.RecordFatal("Application", ex); throw; }
        finally { WindowsUpdateHost.WriteExitConsent(); InstanceBroker?.Dispose(); InstanceBroker = null; Diagnostics = null; }
    }

    private static async Task RunMaintenanceAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1500), token).ConfigureAwait(false);
            await Picvium.Imaging.TemporaryWorkspaceMaintenance.CleanupStaleAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(ShortcutText.Format)
            .LogToTrace();
}
