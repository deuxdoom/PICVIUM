using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Core.Localization;

namespace Picvium.App;

// Tools > Language (T-I18N-01/02): the nine UI languages from lang/ beside the executable, switched in place.
// Bound texts follow the catalog by themselves; this partial refreshes what code composes (status bar, EXIF values,
// toolbar labels, crop ratios, open shortcut help) in the same UI-thread step.
public partial class MainWindow
{
    private bool _languageChanging;

    internal static string ActionId(string code) => "app.language." + code.Replace("-", "", StringComparison.Ordinal);

    private void InitializeLanguages()
    {
        foreach (var language in Languages.Supported)
        {
            var code = language.Code;
            var item = new MenuItem { Name = "Language" + code.Replace("-", "", StringComparison.Ordinal) + "Menu", Header = language.NativeName,
                ToggleType = MenuItemToggleType.Radio, GroupName = "Language" };
            item.Click += OnActionClick;
            LanguageMenu.Items.Add(item);
            Add(ActionId(code), item, _ => ChangeLanguageAsync(code), () => !_preferencesLoading && !_languageChanging,
                available: () => LanguageService.IsAvailable(code), check: () => LanguageService.Current == code, scope: Core.Commands.ActionShortcutScope.Global);
        }
        DimensionsInfo.Text = L.T("info.noImage");
        UpdateMaximizeButton();
        Strings.Localizer.Changed += OnLanguageChanged;
        Closed += (_, _) => Strings.Localizer.Changed -= OnLanguageChanged;
    }

    /// <summary>The saved language, else the OS language; a damaged catalog falls back to English (embedded).</summary>
    private async Task ApplyStartupLanguageAsync(string? saved)
    {
        await LanguageService.ScanAsync();
        var code = Languages.Resolve(saved, CultureInfo.CurrentUICulture);
        try { await LanguageService.ApplyAsync(code, _preferencesLifetime.Token); }
        catch (LanguageCatalogException ex)
        {
            Trace.TraceError($"Language {code}: {ex}");
            await LanguageService.ApplyAsync(Languages.Fallback, _preferencesLifetime.Token);
            ShowStatus(L.F("language.fallback", Languages.Get(code).NativeName, Languages.Get(Languages.Fallback).NativeName));
        }
    }

    private async Task ChangeLanguageAsync(string code)
    {
        if (code == LanguageService.Current) return;
        _languageChanging = true;
        RefreshActionControls();
        try
        {
            await LanguageService.ApplyAsync(code, _preferencesLifetime.Token);
            _preferences = _preferences with { Appearance = _preferences.Appearance with { Language = code } };
            _preferencesDirty = true;
        }
        catch (LanguageCatalogException ex)
        {
            Trace.TraceError($"Language {code}: {ex}");
            ShowStatus(L.F("language.loadFailed", Languages.Get(code).NativeName));
            return;
        }
        finally
        {
            _languageChanging = false;
            if (!_windowClosed) RefreshActionControls();
        }
        if (_preferencesStore is not null && _preferencesCanSave) await PersistPreferencesAsync();
    }

    private static string[] CropRatioLabels() => CropSelection.Ratios.Select(r => r.Label switch
    {
        "free" => L.T("crop.ratio.free"),
        "original" => L.T("crop.ratio.original"),
        var label => label,
    }).ToArray();

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // A window that never opened (so never raised Closed) or belongs to another UI thread stops listening.
        if (_windowClosed || !CheckAccess())
        {
            Strings.Localizer.Changed -= OnLanguageChanged;
            return;
        }
        HideStatus(); // a transient message stays in the language it was written in
        RefreshShortcutHints();
        foreach (var (button, key) in _quickButtonLabels) button.Content = CleanActionName(L.T(key));
        UpdateQuickControls();
        if (_shownPath is null) DimensionsInfo.Text = L.T("info.noImage");
        else if (_fileInformation is null) DimensionsInfo.Text = L.T("info.unreadable");
        UpdateFileTitle();
        UpdateImageInformation();
        UpdateZoomControls();
        ApplyToolbar();
        foreach (var shortcuts in OwnedWindows.OfType<ShortcutsWindow>()) shortcuts.Refresh();
    }

    // app.commandPalette (T2-03c): every available command, with its menu location and shortcut; the choice runs
    // after the palette has closed, through the shared registry.
    private async Task ShowCommandPaletteAsync()
    {
        var paths = ShortcutsWindow.MenuPaths(MainMenu);
        var entries = Actions.Actions.Values.Where(a => a.Id != "app.commandPalette" && a.IsAvailable()).Select(a =>
        {
            var name = a.DisplayName();
            var path = paths.GetValueOrDefault(a.Id, "");
            var parent = path.EndsWith(" > " + name, StringComparison.Ordinal) ? path[..^(name.Length + 3)] : path == name ? "" : path;
            var shortcut = ShortcutFor(a.Id);
            return new Core.Commands.CommandEntry(a.Id, name, parent, shortcut, Actions.CanExecute(a.Id));
        }).ToArray();
        if (await CommandPaletteWindow.ShowAsync(this, entries) is { } id)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ExecuteActionAsync(id));
    }
}
