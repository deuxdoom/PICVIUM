using Avalonia.Threading;
using Picvium.App.Platform;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private byte[]? _monitorProfile;
    private int _monitorRequest;
    private bool _monitorReloadPending;
    private readonly DispatcherTimer _monitorTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private void InitializeMonitorColor()
    {
        _monitorTimer.Tick += async (_, _) => { _monitorTimer.Stop(); await RefreshMonitorProfileAsync(); };
        Opened += async (_, _) => await RefreshMonitorProfileAsync();
        PositionChanged += (_, _) => { if (_preferences.Viewer.MonitorColor) { _monitorTimer.Stop(); _monitorTimer.Start(); } };
        Closed += (_, _) => { _monitorRequest++; _monitorTimer.Stop(); };
    }

    private async Task RefreshMonitorProfileAsync()
    {
        if (_windowClosed) return;
        var request = ++_monitorRequest;
        var enabled = _preferences.Viewer.MonitorColor && MonitorColorProfile.IsSupported;
        var handle = TryGetPlatformHandle()?.Handle ?? 0;
        byte[]? profile = null;
        try
        {
            if (enabled)
                profile = await Task.Run(() =>
                {
                    var bytes = MonitorColorProfile.Read(handle);
                    return bytes is not null && ImageColorManagement.IsDisplayProfile(bytes) ? bytes : null;
                });
            if (_windowClosed || request != _monitorRequest) return;
            var same = (_monitorProfile is null && profile is null) || (_monitorProfile is not null && profile is not null && _monitorProfile.AsSpan().SequenceEqual(profile));
            if (same && !_monitorReloadPending) return;
            if (!same) { _monitorProfile = profile; _monitorReloadPending = _openRequest is not null || _shownPath is not null; }
            if (_shownPath is { } path && _openRequest is null && !_editorOpening && _quickSession is null && !_quickBusy)
            {
                _monitorReloadPending = false;
                var position = CaptureViewerPosition();
                await LoadAsync(path, _pageCount > 1 ? _pageIndex : null, navigating: true);
                if (PathComparer.Equals(path, _shownPath)) RestoreViewerPosition(position);
            }
            if (enabled && profile is null) ShowStatus(Localization.L.T("info.monitorUnavailable"), autoDismiss: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { System.Diagnostics.Trace.TraceWarning($"Monitor profile: {ex.GetType().Name}"); }
    }
}
