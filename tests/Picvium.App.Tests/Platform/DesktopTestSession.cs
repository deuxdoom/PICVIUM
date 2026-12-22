using Avalonia;
using Avalonia.Threading;

namespace Picvium.App.Tests.Platform;

// Opt-in visible Windows run. Uses the app's desktop backend; no external UI Automation client or injected OS input.
internal sealed class DesktopTestSession
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal static DesktopTestSession Instance { get; } = new();

    private DesktopTestSession()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The visible verification run is Windows-only.");
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                _ready.SetResult();
                Dispatcher.UIThread.MainLoop(CancellationToken.None);
            }
            catch (Exception error) { _ready.TrySetException(error); }
        }) { IsBackground = true, Name = "Picvium desktop verification" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal async Task Run(Func<Task<int>> action)
    {
        await _ready.Task;
        await Dispatcher.UIThread.InvokeAsync(action);
    }
}
