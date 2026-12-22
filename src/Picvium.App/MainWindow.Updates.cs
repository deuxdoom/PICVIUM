using System.Diagnostics;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Updates;

namespace Picvium.App;

public partial class MainWindow
{
    private UpdateWindow? _updateWindow;
    private UpdateRelease? _availableUpdate;

    internal async Task StartUpdateServicesAsync()
    {
        await _preferencesReady;
        if (_windowClosed) return;
        var result = await Task.Run(WindowsUpdateHost.FinishStartupAsync);
        if (_windowClosed) return;
        if (result is not null) ShowStatus(result is "complete" or "rolledBack" or "cancelled" or "rebootRequired"
            ? L.T(result switch { "complete" => "update.complete", "rolledBack" => "update.restored",
                "cancelled" => "update.installerCancelled", _ => "update.rebootRequired" })
            : UpdateRecoveryMessage(WindowsUpdateHost.RecoveryDirectory));
        if (!_preferences.Updates.CheckOnStartup) return;
        var token = _preferencesLifetime.Token;
        try
        {
            // Keep recovery immediate. A quick look at a photo shouldn't initialize the network client.
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            if (_preferencesClosing || !_preferences.Updates.CheckOnStartup || _updateWindow is not null ||
                !await Task.Run(() => WindowsUpdateHost.CanInstall(AppContext.BaseDirectory), token)) return;
            token.ThrowIfCancellationRequested();
            using var client = new UpdateClient();
            _availableUpdate = await client.CheckAsync(WindowsUpdateHost.CurrentVersion, token,
                WindowsUpdateHost.PackageKind(AppContext.BaseDirectory));
            if (!_windowClosed && _availableUpdate is { } release) ShowStatus(L.F("update.notice", release.Version.ToString(3)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        { Trace.TraceWarning($"Startup update check: {ex.GetType().Name}"); }
    }

    internal static string UpdateRecoveryMessage(string? directory) => L.F("update.recovery", directory ?? "");

    private async Task ShowUpdatesAsync()
    {
        if (_updateWindow is { } open) { open.Activate(); return; }
        if (_editorOpening || OwnedWindows.Count > 0)
        {
            OwnedWindows.LastOrDefault()?.Activate();
            return;
        }
        var canInstall = await Task.Run(() => WindowsUpdateHost.CanInstall(AppContext.BaseDirectory));
        if (_windowClosed) return;
        using var client = new UpdateClient();
        await OfferUpdateAsync(new UpdateWindow(WindowsUpdateHost.CurrentVersion, canInstall,
            token => client.CheckAsync(WindowsUpdateHost.CurrentVersion, token, WindowsUpdateHost.PackageKind(AppContext.BaseDirectory)),
            (release, progress, token) => Task.Run(() => WindowsUpdateHost.PrepareAsync(AppContext.BaseDirectory, release, progress, token), token), _availableUpdate),
            async plan => await Task.Run(() => WindowsUpdateHost.LaunchHelperAsync(plan)));
    }

    /// <summary>Shows the offer and, once accepted, hands the verified package to <paramref name="launch"/> and closes the viewer.</summary>
    internal async Task OfferUpdateAsync(UpdateWindow dialog, Func<UpdatePlan, Task<IDisposable>> launch)
    {
        _updateWindow = dialog;
        UpdatePlan? plan;
        try { plan = await dialog.ShowDialog<UpdatePlan?>(this); }
        finally { _updateWindow = null; }
        if (plan is null) return;
        // A dialog answers from inside its Closed event, while it is still one of our owned windows. After a real click the
        // code below would run right there and mistake the closing offer for another open window, so let it finish first.
        await Task.Yield();
        var helperStarted = false;
        try
        {
            if (_windowClosed) return;
            if (_saveRequest is not null || _editorOpening || OwnedWindows.Count > 0) { ShowStatus(L.T("update.notApplied")); return; }
            // Use the viewer's real Save/Discard/Cancel path before even starting a waiting helper.
            if (!await ConfirmQuickTransitionAsync()) { ShowStatus(L.T("update.notApplied")); return; }
            if (_windowClosed) return;
            CaptureWindowPreferences();
            if (_preferencesCanSave && _preferencesDirty && !await PersistPreferencesAsync()) return;
            try
            {
                using var helper = await launch(plan);
                helperStarted = true;
                // Consent is written only on actual Closed, after every Closing handler has accepted the shutdown.
                Closed += ApproveUpdateExit;
                Close();
                void ApproveUpdateExit(object? sender, EventArgs args)
                {
                    Closed -= ApproveUpdateExit;
                    // The helper still waits for process exit, including outstanding decoder/settings disposal.
                    WindowsUpdateHost.ApproveExit(plan);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { if (!_windowClosed) ShowStatus(L.F("update.launchFailed", ex.Message)); }
        }
        finally
        {
            if (!helperStarted)
            {
                try { await WindowsUpdateHost.DiscardAsync(plan); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning($"Update cleanup: {ex.GetType().Name}"); }
            }
        }
    }
}
