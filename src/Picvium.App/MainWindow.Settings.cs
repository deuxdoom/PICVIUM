using System.Diagnostics;
using Avalonia.Controls;
using Picvium.App.Platform;
using Picvium.Core.Localization;
using Picvium.Core.Settings;
using Picvium.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow
{
    private PicviumSettings _preferences = new();
    private SettingsStore? _preferencesStore;
    private Task _preferencesReady = Task.CompletedTask;
    private Task<bool>? _preferencesSave;
    private readonly CancellationTokenSource _preferencesLifetime = new();
    private bool _preferencesLoading, _preferencesCanSave, _preferencesDirty, _preferencesClosing, _preferencesCloseConfirmed, _windowClosed;

    private void InitializeSettings()
    {
        Closing += OnPreferencesClosing;
        Closed += async (_, _) =>
        {
            _windowClosed = true;
            _preferencesLifetime.Cancel();
            await _preferencesReady;
            if (_preferencesSave is { } saving) await saving;
            _preferencesStore?.Dispose();
            _preferencesLifetime.Dispose();
        };
    }

    internal Task EnableRuntimePreferences()
    {
        _preferencesLoading = true;
        return _preferencesReady = LoadRuntimePreferencesAsync();
    }

    private async Task LoadRuntimePreferencesAsync()
    {
        try
        {
            var paths = await Task.Run(() => RuntimePaths.Resolve(AppContext.BaseDirectory));
            await InitializePreferencesAsync(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Settings paths: {ex}");
            try { await ApplyStartupLanguageAsync(null); }
            catch (LanguageCatalogException language) { Trace.TraceError($"Language: {language}"); }
            _preferencesLoading = false;
            if (!_windowClosed) { RefreshActionControls(); ShowStatus(L.T("settings.pathFailed")); }
        }
    }

    internal Task InitializePreferencesAsync(IRuntimePaths paths)
        => _preferencesReady = LoadPreferencesCoreAsync(paths);

    private async Task LoadPreferencesCoreAsync(IRuntimePaths paths)
    {
        _preferencesLoading = true;
        RefreshActionControls();
        _preferencesStore = new SettingsStore(paths);
        _runtimePaths = paths;
        _diskThumbnails = new ThumbnailDiskCache(Path.Combine(paths.CacheDirectory, "thumbnails-v2"));
        try
        {
            var result = await _preferencesStore.LoadAsync(_preferencesLifetime.Token);
            if (_windowClosed) return;
            _preferencesCanSave = result.CanSave;
            // Image panels are session choices: every launch starts with them closed,
            // including older settings that retained an open sidebar or thumbnail strip.
            await ApplyStartupLanguageAsync(result.Settings.Appearance.Language);
            if (_windowClosed) return;
            ApplyPreferences(result.Settings with
            {
                Appearance = result.Settings.Appearance with { ShowThumbnails = false },
                Metadata = result.Settings.Metadata with { ShowSidebar = false },
            });
            RestoreWindowPlacement(result.Settings.Window);
            _ = ApplyIconThemeAsync(result.Settings.Appearance.IconTheme);
            foreach (var issue in result.Issues) Trace.TraceWarning($"Settings {issue.Key}: {issue.Reason}");
            var notice = result.State switch
            {
                SettingsLoadState.FutureVersion => L.T("settings.future"),
                SettingsLoadState.RecoveredBackup => L.T("settings.recovered"),
                SettingsLoadState.DefaultsAfterCorruption => L.T("settings.corrupt"),
                SettingsLoadState.Unavailable => L.T("settings.unavailable"),
                _ => result.Issues.Any(i => !i.Reason.StartsWith("Unknown field", StringComparison.Ordinal)) ? L.T("settings.someReset") : null,
            };
            if (notice is not null) ShowStatus(notice);
            if (result.State == SettingsLoadState.Missing && _preferencesCanSave)
            {
                _preferencesDirty = true;
                await PersistPreferencesAsync();
            }
        }
        catch (OperationCanceledException) when (_preferencesLifetime.IsCancellationRequested) { }
        finally
        {
            _preferencesLoading = false;
            if (!_windowClosed) RefreshActionControls();
        }
    }

    private void ApplyPreferences(PicviumSettings settings)
    {
        var oldViewer = _preferences.Viewer;
        var shortcutsChanged = !ReferenceEquals(settings.Shortcuts, _preferences.Shortcuts)
            && (settings.Shortcuts.Count != 0 || _preferences.Shortcuts.Count != 0);
        _preferences = settings;
        if (shortcutsChanged)
        {
            var shortcuts = new ShortcutBindings(Actions, settings.Shortcuts);
            ApplyShortcutBindings(shortcuts);
            if (shortcuts.Recovered) ShowStatus(L.T("settings.someReset"));
        }
        _smooth = settings.Viewer.Smooth;
        _showToolBar = settings.Appearance.ShowToolbar;
        _showStatusBar = settings.Appearance.ShowStatusBar;
        _autoHideMenu = settings.Appearance.AutoHideMenu;
        _showThumbnails = settings.Appearance.ShowThumbnails;
        _showMetadata = settings.Metadata.ShowSidebar;
        ApplyViewerAppearance();
        ApplyToolbar();
        UpdateChrome();
        UpdateView();
        if (_shownPath is { } path && (oldViewer.Sort != settings.Viewer.Sort || oldViewer.Descending != settings.Viewer.Descending
            || oldViewer.Wrap != settings.Viewer.Wrap || oldViewer.HideRawJpeg != settings.Viewer.HideRawJpeg)) _ = ListFolderAsync(path);
        _ = RefreshMonitorProfileAsync();
    }

    private void PreferencesChanged()
    {
        if (_preferencesLoading) return;
        _preferences = _preferences with
        {
            Viewer = _preferences.Viewer with { Smooth = _smooth },
            Appearance = _preferences.Appearance with { ShowToolbar = _showToolBar, ShowStatusBar = _showStatusBar, AutoHideMenu = _autoHideMenu, ShowThumbnails = _showThumbnails },
            Metadata = _preferences.Metadata with { ShowSidebar = _showMetadata },
        };
        _preferencesDirty = true;
    }

    private async Task ShowPreferencesAsync()
    {
        if (await SettingsWindow.ShowAsync(this, _preferences, _preferencesCanSave, _preferencesStore?.FilePath) is not { } settings) return;
        var language = settings.Appearance.Language;
        ApplyPreferences(settings with { Appearance = settings.Appearance with { Language = _preferences.Appearance.Language } });
        _preferencesDirty = true;
        // Same path as Tools > Language: the catalog and fonts load first; a failure keeps the current language.
        if (language is not null && language != LanguageService.Current) await ChangeLanguageAsync(language);
        if (_preferencesStore is not null && _preferencesCanSave) await PersistPreferencesAsync();
    }

    private Task<bool> PersistPreferencesAsync()
        => _preferencesSave is { IsCompleted: false } pending ? pending : _preferencesSave = SavePreferencesCoreAsync();

    private async Task<bool> SavePreferencesCoreAsync()
    {
        if (_preferencesStore is null || !_preferencesCanSave) return true;
        try
        {
            // Everyone who asks while a save runs waits for this task, so a change made meanwhile is written here too.
            PicviumSettings snapshot;
            do
            {
                snapshot = _preferences;
                await _preferencesStore.SaveAsync(snapshot, _preferencesLifetime.Token);
            }
            while (!ReferenceEquals(snapshot, _preferences));
            _preferencesDirty = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            Trace.TraceError($"Settings save: {ex}");
            if (!_windowClosed) ShowStatus(L.T("settings.saveFailed"));
            return false;
        }
    }

    private async void OnPreferencesClosing(object? sender, WindowClosingEventArgs e)
    {
        if (e.Cancel || _preferencesCloseConfirmed) return;
        CaptureWindowPreferences();
        if (_preferencesStore is null || !_preferencesCanSave || !_preferencesDirty) return;
        e.Cancel = true;
        if (_preferencesClosing) return;
        _preferencesClosing = true;
        SuspendViewerWorkForClose();
        RefreshActionControls();
        try
        {
            while (_preferencesDirty)
            {
                if (await PersistPreferencesAsync()) continue;
                var choice = await ChoiceDialog.ShowAsync(this, L.T("settings.saveTitle"), L.T("settings.saveFailedShort"),
                    [L.T("settings.retry"), L.T("settings.closeWithoutSaving"), L.T("common.cancel")], 0, 2);
                if (choice == 2) return;
                if (choice == 1) break;
            }
            _preferencesCloseConfirmed = true;
            Close();
        }
        finally
        {
            _preferencesClosing = false;
            if (!_windowClosed) ResumeViewerWorkAfterCancelledClose();
            if (!_windowClosed) RefreshActionControls();
        }
    }

    private int PreferredQuality(SaveFormatInfo format) => format.Name switch
    {
        "JPEG" => _preferences.Export.JpegQuality,
        "WebP" => _preferences.Export.WebpQuality,
        "AVIF" => _preferences.Export.AvifQuality,
        "JPEG XL" => _preferences.Export.JpegXlQuality,
        _ => format.DefaultQuality,
    };
    private Picvium.Core.Imaging.ImageSaveOptions PreferredEncoding => _preferences.Export.Options;
}
