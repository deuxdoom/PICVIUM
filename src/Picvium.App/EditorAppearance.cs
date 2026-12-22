using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Picvium.App.Platform;

namespace Picvium.App;

internal static class EditorAppearance
{
    internal static void Apply(Window window)
    {
        if (window.Classes.Contains("graphiteEditor")) return;
        window.Classes.Add("graphiteEditor");
        window.RequestedThemeVariant = ThemeVariant.Dark;
        window.Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://Picvium/"))
        { Source = new Uri("avares://Picvium/Styles/EditorGraphiteTokens.axaml") });
        window.Styles.Add(new StyleInclude(new Uri("avares://Picvium/"))
        { Source = new Uri("avares://Picvium/Styles/EditorGraphite.axaml") });
        var overrides = new List<string>(); var closed = false;
        void Refresh()
        {
            if (closed) return;
            foreach (var key in overrides) window.Resources.Remove(key);
            overrides.Clear();
            var contrast = EditorThemePlatform.HighContrastPalette();
            window.RequestedThemeVariant = ThemeVariant.Dark;
            if (contrast is not null)
            {
                foreach (var (key, color) in contrast) { window.Resources[key] = new SolidColorBrush(color); overrides.Add(key); }
                var background = contrast["Background"];
                window.RequestedThemeVariant = background.R + background.G + background.B > 384 ? ThemeVariant.Light : ThemeVariant.Dark;
            }
            // Fluent's popup is a separate template root. Alias its actual keys to the same semantic brushes.
            window.Resources["ComboBoxDropDownBackground"] = window.FindResource("SurfaceElevated");
            window.Resources["ComboBoxDropDownBorderBrush"] = window.FindResource("Border");
            foreach (var suffix in new[] { "", "Focused", "PointerOver" })
            {
                window.Resources["TextControlBackground" + suffix] = window.FindResource("EditorInput");
                window.Resources["TextControlForeground" + suffix] = window.FindResource("TextPrimary");
            }
            window.Resources["TextControlBorderBrushFocused"] = window.FindResource("Accent");
            window.Resources["TextControlBackgroundDisabled"] = window.FindResource("EditorToolbar");
            window.Resources["TextControlForegroundDisabled"] = window.FindResource("EditorMutedText");
            window.Resources["TextControlBorderBrushDisabled"] = window.FindResource("EditorSeparator");
            window.Resources["RepeatButtonBackgroundDisabled"] = window.FindResource("EditorToolbar");
            window.Resources["RepeatButtonForegroundDisabled"] = window.FindResource("EditorMutedText");
            EditorThemePlatform.Caption(window, contrast is null ? Brush("EditorTitleBar") : null, contrast is null ? Brush("TextPrimary") : null);
        }
        Color Brush(string key) => ((ISolidColorBrush)window.FindResource(key)!).Color;
        void Changed(object? sender, PlatformColorValues colors) => Dispatcher.UIThread.Post(Refresh);
        var settings = Application.Current?.PlatformSettings;
        if (settings is not null) settings.ColorValuesChanged += Changed;
        window.Opened += (_, _) => Refresh();
        window.Closed += (_, _) => { closed = true; if (settings is not null) settings.ColorValuesChanged -= Changed; };
        Refresh();
    }

    internal static void Inherit(Window window, Window owner)
    {
        if (!owner.Classes.Contains("graphiteEditor")) return;
        Apply(window);
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("SurfaceElevated"));
    }
}
