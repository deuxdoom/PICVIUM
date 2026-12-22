using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Updates;

namespace Picvium.App;

internal sealed record UpdateProgress(long Bytes, bool Verifying);

/// <summary>A compact viewer dialog: an offer, download/verification, then an explicit restart.</summary>
internal sealed class UpdateWindow : Window
{
    private readonly Version _current;
    private readonly Func<CancellationToken, Task<UpdateRelease?>> _check;
    private readonly Func<UpdateRelease, IProgress<UpdateProgress>, CancellationToken, Task<UpdatePlan>> _prepare;
    private readonly bool _canInstall;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextBlock _versions = new() { Name = "UpdateVersions", FontSize = 23, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { Name = "UpdateStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _bytes = new() { Name = "UpdateBytes", TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = .75 };
    private readonly TextBlock _details = new() { Name = "UpdateDetails", TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };
    private readonly TextBlock _notes = new() { Name = "UpdateNotes", TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Name = "UpdateProgress", Minimum = 0, Maximum = 100, Height = 5 };
    private readonly Button _primary = new() { Name = "UpdatePrimary", MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _later = new() { Name = "UpdateLater", MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch };
    private UpdateRelease? _release;
    private UpdatePlan? _plan;
    private bool _busy, _closed, _installChosen;
    private long _received;
    private string _statusKey = "update.checking", _primaryKey = "update.check";

    internal UpdateWindow(Version current, bool canInstall, Func<CancellationToken, Task<UpdateRelease?>> check,
        Func<UpdateRelease, IProgress<UpdateProgress>, CancellationToken, Task<UpdatePlan>> prepare, UpdateRelease? knownRelease = null)
    {
        _current = current; _canInstall = canInstall; _check = check; _prepare = prepare; _release = knownRelease;
        Name = "UpdateWindow"; Loc.SetKey(this, "update.title"); Icon = WindowIcons.Settings;
        Width = 560; Height = 480; MinWidth = 420; MinHeight = 360;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background")); Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var label = new TextBlock { FontSize = 12, Opacity = .75 }; Loc.SetKey(label, "update.channel");
        var summary = new StackPanel { Spacing = 10, Margin = new Thickness(24, 22, 24, 14), Children = { label, _versions, _status, _bytes, _progress } };
        var body = new StackPanel { Spacing = 12, Margin = new Thickness(24, 0, 24, 12), Children = { _notes, _details } };
        var note = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = .75 }; Loc.SetKey(note, "update.preserve");
        body.Children.Add(note);
        var buttons = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 10, Margin = new Thickness(24, 12, 24, 20) };
        buttons.Children.Add(_later); Grid.SetColumn(_primary, 1); buttons.Children.Add(_primary); _primary.Classes.Add("primary");
        var grid = new Grid { RowDefinitions = new("Auto,*,Auto") };
        grid.Children.Add(summary);
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1); grid.Children.Add(scroll); Grid.SetRow(buttons, 2); grid.Children.Add(buttons); Content = grid;
        _primary.Click += async (_, _) => await PrimaryAsync();
        _later.Click += (_, _) => Close(null);
        Opened += async (_, _) => { if (_release is null) await CheckAsync(); else ShowRelease(); };
        Closing += (_, _) => { if (!_closed) _lifetime.Cancel(); };
        Closed += async (_, _) =>
        {
            if (_closed) return;
            _closed = true; Strings.Localizer.Changed -= LanguageChanged;
            if (!_busy) _lifetime.Dispose();
            if (_plan is not null && !_installChosen) await DiscardAsync(_plan);
        };
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Close(null); } };
        Strings.Localizer.Changed += LanguageChanged;
        Refresh();
    }

    private void LanguageChanged(object? sender, EventArgs e) { if (!_closed && CheckAccess()) Refresh(); }
    private void Refresh()
    {
        _versions.Text = _release is null ? "Picvium " + _current.ToString(3) : L.F("update.versions", _current.ToString(3), _release.Version.ToString(3));
        _status.Text = L.T(_statusKey);
        _bytes.Text = _release?.Asset is { } asset ? L.F("update.bytes", (_received / 1048576d).ToString("0.0"), (asset.Size / 1048576d).ToString("0.0")) : "";
        _primary.Content = new TextBlock { Text = L.T(_primaryKey), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        _later.Content = new TextBlock { Text = L.T(_busy ? "common.cancel" : "update.later"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        _primary.IsEnabled = !_busy;
        _progress.IsIndeterminate = _busy && _statusKey is "update.checking" or "update.verifying";
    }

    private void ShowRelease()
    {
        _notes.Text = _release?.Notes ?? "";
        _statusKey = _release is null ? "update.current" : !_canInstall ? "update.manual" : _release.Asset is null ? "update.unverified" : "update.available";
        _primaryKey = _release is null ? "update.check" : !_canInstall || _release.Asset is null ? "update.releasePage" : "update.download";
        Refresh();
    }

    private async Task CheckAsync()
    {
        _busy = true; _statusKey = "update.checking"; _details.IsVisible = false; Refresh();
        try { _release = await _check(_lifetime.Token); if (!_closed) ShowRelease(); }
        catch (OperationCanceledException) { if (!_closed) { _statusKey = "update.failed"; _primaryKey = "update.check"; } }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException)
        { if (!_closed) ShowFailure(ex); }
        finally { _busy = false; if (!_closed) Refresh(); else _lifetime.Dispose(); }
    }

    private async Task PrimaryAsync()
    {
        if (_busy) return;
        if (_plan is not null) { _installChosen = true; Close(_plan); return; }
        if (_release is null) { await CheckAsync(); return; }
        if (!_canInstall || _release.Asset is null) { await DesktopShell.OpenUri(this, _release.Page); return; }
        _busy = true; _statusKey = "update.downloading"; _details.IsVisible = false; Refresh();
        try
        {
            var progress = new Progress<UpdateProgress>(p =>
            {
                if (_closed || !_busy || _plan is not null) return;
                _received = p.Bytes; _statusKey = p.Verifying ? "update.verifying" : "update.downloading";
                _progress.Value = 100d * p.Bytes / _release.Asset.Size; Refresh();
            });
            _plan = await _prepare(_release, progress, _lifetime.Token);
            if (_closed) { await DiscardAsync(_plan); _plan = null; }
            if (!_closed)
            {
                _received = _release.Asset.Size; _progress.Value = 100;
                _statusKey = _release.PackageKind == UpdatePackageKind.Installed ? "update.installerReady" : "update.ready";
                _primaryKey = _release.PackageKind == UpdatePackageKind.Installed ? "update.openInstaller" : "update.install";
            }
        }
        catch (OperationCanceledException) { if (!_closed) _statusKey = "update.failed"; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { if (!_closed) ShowFailure(ex); }
        finally { _busy = false; if (!_closed) Refresh(); else _lifetime.Dispose(); }
    }

    private void ShowFailure(Exception exception)
    {
        _statusKey = "update.failed"; _primaryKey = _release is null ? "update.check" : "update.download";
        _details.Text = exception.Message; _details.IsVisible = true;
    }

    private static async Task DiscardAsync(UpdatePlan plan)
    {
        try { await WindowsUpdateHost.DiscardAsync(plan); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"Update cleanup: {ex.GetType().Name}"); }
    }
}
