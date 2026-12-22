using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Platform;
using Picvium.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

/// <summary>
/// Tools > Associate supported images (T-WIN-02). Registers every openable format with the running Picvium in one step
/// and opens Windows' own default-apps page for the final choice; the status shows what Windows actually opens.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class FileAssociationsWindow : Window
{
    private readonly TextBlock _status = new() { Name = "AssociationStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _defaults = new() { Name = "AssociationDefaults", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _result = new() { Name = "AssociationResult", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly Button _register, _refresh, _unregister;
    private readonly IReadOnlyList<AssociationType> _types;
    private readonly string? _executable;
    private bool _busy, _closeWhenReady, _closed;

    internal static IReadOnlyList<AssociationType> SupportedTypes()
        => ImageFormats.All.SelectMany(f => f.Extensions.Select(e => new AssociationType(e, L.F("assoc.typeName", f.Name))))
            .DistinctBy(t => t.Extension, StringComparer.Ordinal).ToArray();

    private FileAssociationsWindow()
    {
        Name = "FileAssociationsWindow"; Title = L.T("assoc.title");
        Width = 560; Height = 520; MinWidth = 440; MinHeight = 400;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        _types = SupportedTypes();
        _executable = FileAssociations.ExecutablePath();
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = L.F("assoc.intro", _types.Count) });
        body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
            Text = L.T("assoc.policy") });
        body.Children.Add(new TextBlock { Text = L.T("assoc.extensions"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        body.Children.Add(new SelectableTextBlock { Name = "AssociationExtensions", TextWrapping = TextWrapping.Wrap, FontSize = 12,
            Text = string.Join(", ", _types.Select(t => "." + t.Extension)) });
        body.Children.Add(new TextBlock { Text = L.T("assoc.status"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        body.Children.Add(_status);
        body.Children.Add(_defaults);
        body.Children.Add(_result);
        if (_executable is not null)
            body.Children.Add(new TextBlock { Text = L.F("assoc.executable", _executable), FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

        _register = new Button { Name = "AssociationRegister", Content = L.T("assoc.register"), IsDefault = true };
        _register.Classes.Add("primary");
        _refresh = new Button { Name = "AssociationRefresh", Content = L.T("assoc.refresh") };
        _unregister = new Button { Name = "AssociationUnregister", Content = L.T("assoc.unregister") };
        var close = new Button { Name = "AssociationClose", Content = L.T("common.close"), MinWidth = 80, IsCancel = true };
        _register.Click += async (_, _) => await RegisterAsync();
        _refresh.Click += async (_, _) => await RefreshAsync();
        _unregister.Click += async (_, _) => await UnregisterAsync();
        close.Click += (_, _) => Close();

        var grid = new Grid { RowDefinitions = new("*,Auto") };
        grid.Children.Add(new ScrollViewer { Content = body });
        var buttons = new WrapPanel { Margin = new Thickness(20, 8, 20, 16), HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8 };
        foreach (var button in new[] { _register, _refresh, _unregister, close }) buttons.Children.Add(button);
        Grid.SetRow(buttons, 1); grid.Children.Add(buttons);
        Content = grid;
        Closing += (_, e) => { if (_busy) { e.Cancel = true; _closeWhenReady = true; } };
        Closed += (_, _) => _closed = true;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Opened += async (_, _) => await RefreshAsync();
    }

    public static Task ShowAsync(Window owner) => new FileAssociationsWindow().ShowDialog(owner);

    private async Task RunAsync(Func<FileAssociationRegistrar, AssociationStatus> work, string? success)
    {
        if (_busy || _closed) return;
        _busy = true;
        foreach (var button in new[] { _register, _refresh, _unregister }) button.IsEnabled = false;
        try
        {
            // HKEY_CURRENT_USER is a predefined key: it is not disposed here.
            var status = await Task.Run(() => work(new FileAssociationRegistrar(FileAssociations.Root(), WindowsInstallation.IsInstalled(_executable))));
            Show(status);
            if (success is not null) _result.Text = success;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or System.ComponentModel.Win32Exception)
        {
            Trace.TraceError($"File associations: {ex}");
            _result.Text = L.F("assoc.failed", ex.Message);
        }
        finally
        {
            _busy = false;
            _refresh.IsEnabled = true;
            _register.IsEnabled = _executable is not null;
            _unregister.IsEnabled = _status.Tag is AssociationState.Registered or AssociationState.RegisteredElsewhere;
            if (_closeWhenReady) Close(); // do not dispose a private/query registry root while its worker is using it
        }
    }

    private AssociationStatus Query(FileAssociationRegistrar registrar)
        => FileAssociations.Query(registrar, _executable, _types.Select(t => t.Extension).ToArray());

    private Task RefreshAsync() => RunAsync(Query, null);

    private async Task RegisterAsync()
    {
        if (_executable is null) return;
        await RunAsync(registrar =>
        {
            registrar.Register(_executable, _types, L.T("assoc.description"));
            FileAssociations.NotifyChanged();
            return Query(registrar);
        }, null);
        if (_closed || _status.Tag is not AssociationState.Registered) return;
        try
        {
            FileAssociations.OpenSettings(FileAssociations.SettingsUri);
            _result.Text = L.T("assoc.registeredOpen");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _result.Text = L.T("assoc.settingsFailed");
        }
    }

    private Task UnregisterAsync() => RunAsync(registrar =>
    {
        registrar.Unregister(_types.Select(t => t.Extension), _executable);
        FileAssociations.NotifyChanged();
        return Query(registrar);
    }, L.T("assoc.unregistered"));

    private void Show(AssociationStatus status)
    {
        _status.Tag = status.State;
        _status.Text = status.State switch
        {
            AssociationState.Registered => L.F("assoc.stateRegistered", status.Extensions.Count),
            AssociationState.RegisteredElsewhere => L.F("assoc.stateElsewhere", status.RegisteredPath),
            _ => L.T("assoc.stateNone"),
        };
        var count = status.DefaultExtensions.Count;
        _defaults.Text = count == 0
            ? L.F("assoc.defaults", 0, _types.Count)
            : L.F("assoc.defaultsList", count, _types.Count, string.Join(", ", status.DefaultExtensions.Select(e => "." + e)));
    }
}
