using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Settings;
using Picvium.Core.Theming;
using Picvium.Imaging;

namespace Picvium.App;

// Toolbar icon themes: themes/<id>.theme ZIP files beside the executable (and in the settings folder when installed).
// Legacy folders/.zip/.pvtheme remain readable. Archives are read directly, without extracting files to disk;
// the built-in vector icons remain the fallback for a missing or damaged icon.
public partial class MainWindow
{
    internal const string PauseIconKey = "view.playPause.pause";
    private readonly Dictionary<Button, Control> _builtinIcons = [];
    private Control? _builtinCustomizeIcon;
    private Dictionary<string, Bitmap> _themeBitmaps = new(StringComparer.Ordinal);
    private CancellationTokenSource? _iconThemeLoad;
    private IRuntimePaths? _runtimePaths;
    private string _activeIconTheme = IconThemes.DefaultId;

    internal IReadOnlyList<string> IconThemeRoots
    {
        get
        {
            var roots = new List<string> { Path.Combine(AppContext.BaseDirectory, "themes") };
            if (_runtimePaths is { IsPortable: false } paths) roots.Add(Path.Combine(paths.SettingsDirectory, "themes"));
            return roots;
        }
    }

    /// <summary>Where users drop new themes: beside the executable when portable, else the settings folder.</summary>
    private string UserThemeFolder => _runtimePaths is { IsPortable: false } paths
        ? Path.Combine(paths.SettingsDirectory, "themes") : Path.Combine(AppContext.BaseDirectory, "themes");

    internal string ActiveIconTheme => _activeIconTheme;

    internal Task? IconThemeLoading { get; private set; }

    private readonly MenuItem _iconThemeFolderItem = new() { Name = "IconThemeFolderMenu" };
    private int _iconThemeMenuGeneration;

    private void InitializeIconThemes()
    {
        // Theme rows run app.iconTheme with their theme ID; from the command palette it moves to the next theme.
        Add("app.iconTheme", IconThemeMenu, parameter => parameter is string id ? SelectIconThemeAsync(id) : SelectNextIconThemeAsync(),
            () => !_preferencesLoading, scope: Core.Commands.ActionShortcutScope.Global, bindPrimary: false, label: "menu.tools.iconTheme");
        Loc.SetKey(_iconThemeFolderItem, "menu.tools.iconThemeFolder");
        _iconThemeFolderItem.Click += OnActionClick;
        Add("app.iconThemeFolder", _iconThemeFolderItem, _ => OpenIconThemeFolderAsync(), () => true,
            scope: Core.Commands.ActionShortcutScope.Global, label: "menu.tools.iconThemeFolder");
        IconThemeMenu.Items.Add(_iconThemeFolderItem);
        foreach (var (button, icon) in _toolbarIcons) _builtinIcons[button] = icon;
        _builtinCustomizeIcon = ToolbarCustomizeButton.Content as Control;
        IconThemeMenu.SubmenuOpened += (_, _) => PopulateIconThemeMenu();
        PopulateIconThemeMenu();
        ScalingChanged += (_, _) => _ = ApplyIconThemeAsync(_activeIconTheme);
        Closed += (_, _) => { _iconThemeLoad?.Cancel(); foreach (var bitmap in _themeBitmaps.Values) bitmap.Dispose(); _themeBitmaps.Clear(); };
    }

    // Themes are found again whenever the menu opens, so a newly added theme appears without restarting.
    private void PopulateIconThemeMenu() => _ = PopulateIconThemeMenuAsync();

    private async Task PopulateIconThemeMenuAsync()
    {
        if (_windowClosed) return;
        var generation = ++_iconThemeMenuGeneration;
        var roots = IconThemeRoots;
        IReadOnlyList<IconThemeInfo> themes;
        try { themes = await Task.Run(() => IconThemes.Discover(roots), _preferencesLifetime.Token); }
        catch (OperationCanceledException) { return; }
        if (_windowClosed || generation != _iconThemeMenuGeneration) return;
        IconThemeMenu.Items.Clear();
        var language = LanguageService.Current ?? "en";
        foreach (var theme in themes)
        {
            var item = new MenuItem
            {
                Header = theme.DisplayName(language) + (theme.Author is { } author && !theme.Id.Equals(IconThemes.DefaultId, StringComparison.OrdinalIgnoreCase) ? $" ({author})" : ""),
                ToggleType = MenuItemToggleType.Radio, GroupName = "IconTheme", Tag = "app.iconTheme", CommandParameter = theme.Id,
                IsChecked = theme.Id.Equals(_activeIconTheme, StringComparison.OrdinalIgnoreCase),
            };
                item.Click += async (_, e) => { e.Handled = true; await ExecuteActionAsync("app.iconTheme", theme.Id); };
            IconThemeMenu.Items.Add(item);
        }
        IconThemeMenu.Items.Add(new Separator());
        IconThemeMenu.Items.Add(_iconThemeFolderItem);
    }

    private async Task OpenIconThemeFolderAsync()
    {
        try { await DesktopShell.OpenFolder(this, UserThemeFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException) { ShowStatus(L.T("iconTheme.folderFailed")); }
    }

    private async Task SelectNextIconThemeAsync()
    {
        if (_windowClosed) return;
        var roots = IconThemeRoots;
        var themes = await Task.Run(() => IconThemes.Discover(roots), _preferencesLifetime.Token);
        if (_windowClosed || themes.Count == 0) return;
        var index = themes.ToList().FindIndex(t => t.Id.Equals(_activeIconTheme, StringComparison.OrdinalIgnoreCase));
        await SelectIconThemeAsync(themes[(index + 1) % themes.Count].Id);
    }

    internal async Task SelectIconThemeAsync(string id)
    {
        await ApplyIconThemeAsync(id);
        if (_windowClosed) return;
        var saved = id.Equals(IconThemes.DefaultId, StringComparison.OrdinalIgnoreCase) ? null : id;
        if (_preferences.Appearance.IconTheme == saved) return;
        _preferences = _preferences with { Appearance = _preferences.Appearance with { IconTheme = saved } };
        _preferencesDirty = true;
        if (_preferencesStore is not null && _preferencesCanSave) await PersistPreferencesAsync();
    }

    /// <summary>Renders the theme's icons off the UI thread at the window's pixel scale, then swaps them in.</summary>
    internal Task ApplyIconThemeAsync(string? id) => IconThemeLoading = ApplyIconThemeCoreAsync(id ?? IconThemes.DefaultId);

    private async Task ApplyIconThemeCoreAsync(string id)
    {
        if (_windowClosed) return;
        _iconThemeLoad?.Cancel();
        var load = _iconThemeLoad = new CancellationTokenSource();
        try
        {
            var token = load.Token;
            var keys = _builtinIcons.Keys.Select(b => b.Tag as string).OfType<string>().Append(PauseIconKey).Append("app.customizeToolbar").Distinct().ToArray();
            var pixels = Math.Clamp((int)Math.Ceiling(20 * RenderScaling), 16, IconRasterizer.MaxPixelSize);
            var roots = IconThemeRoots;
            var cache = _runtimePaths is { } paths ? Path.Combine(paths.CacheDirectory, "icons") : null;
            Dictionary<string, Bitmap> icons;
            try
            {
                // The built-in vectors already draw the first frame. A cold theme cache must not start
                // the native image engine while the viewer and its fonts are still being initialized.
                await _shownReady.Task.WaitAsync(token);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background, token);
                icons = await Task.Run(() => RenderTheme(roots, id, keys, pixels, cache, token), token);
            }
            catch (OperationCanceledException) { return; }
            if (token.IsCancellationRequested || _windowClosed) { foreach (var bitmap in icons.Values) bitmap.Dispose(); return; }
            // Play and pause switch places on the same button: a theme uses its own pair or none of it.
            if (icons.ContainsKey("view.playPause") != icons.ContainsKey(PauseIconKey))
                foreach (var key in new[] { "view.playPause", PauseIconKey })
                    if (icons.Remove(key, out var unpaired)) unpaired.Dispose();
            var previous = _themeBitmaps;
            _themeBitmaps = icons;
            _activeIconTheme = icons.Count > 0 || id.Equals(IconThemes.DefaultId, StringComparison.OrdinalIgnoreCase) ? id : IconThemes.DefaultId;
            foreach (var (button, builtin) in _builtinIcons)
                _toolbarIcons[button] = button.Tag is string key && icons.TryGetValue(key, out var bitmap) ? ThemeIcon(bitmap) : builtin;
            ToolbarCustomizeButton.Content = icons.TryGetValue("app.customizeToolbar", out var customize) ? ThemeIcon(customize) : _builtinCustomizeIcon;
            _toolbarTips.Clear();
            ApplyToolbar();
            UpdatePlayPauseButton(_playPauseShowsPause);
            foreach (var bitmap in previous.Values) bitmap.Dispose();
        }
        finally
        {
            if (_iconThemeLoad == load) _iconThemeLoad = null;
            load.Dispose();
        }
    }

    private static Dictionary<string, Bitmap> RenderTheme(IReadOnlyList<string> roots, string id, string[] keys, int pixels, string? cache, CancellationToken token)
    {
        var icons = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        var themes = IconThemes.Discover(roots);
        var theme = themes.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? themes.FirstOrDefault(t => t.Id.Equals(IconThemes.DefaultId, StringComparison.OrdinalIgnoreCase));
        if (theme is null) return icons; // no theme files at all: the built-in icons stay
        try
        {
            using var package = IconThemes.Open(theme);
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (package.TryRead(key) is not { } file) continue;
                    var cachedPath = cache is null ? null : IconBitmapCache.EntryPath(cache, file, pixels);
                    if (cachedPath is not null && IconBitmapCache.Read(cachedPath, pixels) is { } cached)
                    {
                        icons[key] = cached;
                        continue;
                    }
                    using var decoded = IconRasterizer.Render(file.Data, file.IsSvg ? IconFileKind.Svg : IconFileKind.Png, pixels, token);
                    var bitmap = new WriteableBitmap(new PixelSize(decoded.Size.Width, decoded.Size.Height), new Vector(96, 96),
                        PixelFormat.Bgra8888, AlphaFormat.Unpremul);
                    try
                    {
                        using (var buffer = bitmap.Lock()) decoded.CopyBgraTo(buffer.Address, buffer.RowBytes, token);
                        if (cachedPath is not null) IconBitmapCache.Write(cachedPath, bitmap, token);
                        icons[key] = bitmap;
                    }
                    catch { bitmap.Dispose(); throw; }
                }
                catch (Exception ex) when (ex is ImageDecodeException or InvalidDataException or IOException)
                {
                    Trace.TraceWarning($"Icon theme {theme.Id}: {key} uses the built-in icon ({ex.GetType().Name}).");
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Trace.TraceWarning($"Icon theme {theme.Id} could not be read ({ex.GetType().Name}).");
        }
        catch { foreach (var bitmap in icons.Values) bitmap.Dispose(); throw; }
        if (cache is not null) IconBitmapCache.Trim(cache);
        return icons;
    }

    // Same 20 DIP footprint as the built-in icons; the bitmap already has the device pixels.
    private static Image ThemeIcon(Bitmap bitmap)
    {
        var image = new Image { Source = bitmap, Width = 20, Height = 20, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(image, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        return image;
    }
}
