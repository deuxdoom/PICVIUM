using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Localization;
using Picvium.Core.Settings;

namespace Picvium.App;

internal sealed class SettingsWindow : Window
{
    private SettingsWindow(PicviumSettings current, bool canSave, string? filePath)
    {
        Name = "SettingsWindow"; Title = L.T("settings.title");
        Icon = WindowIcons.Settings;
        Width = 520; Height = 560; MinWidth = 440; MinHeight = 420;
        ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background"));
        Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var toolbar = new CheckBox { Name = "SettingsToolbar", Content = L.T("settings.toolbar"), IsChecked = current.Appearance.ShowToolbar };
        var status = new CheckBox { Name = "SettingsStatusBar", Content = L.T("settings.statusBar"), IsChecked = current.Appearance.ShowStatusBar };
        var smooth = new CheckBox { Name = "SettingsSmooth", Content = L.T("settings.smooth"), IsChecked = current.Viewer.Smooth };
        var updates = new CheckBox { Name = "SettingsUpdates", IsChecked = current.Updates.CheckOnStartup,
            Content = new TextBlock { Text = L.T("update.startup"), TextWrapping = TextWrapping.Wrap } };
        NumericUpDown Quality(string name, int value) => new() { Name = name, Minimum = 1, Maximum = 100, Value = value, Increment = 1, FormatString = "0", Width = 110 };
        var jpeg = Quality("SettingsJpegQuality", current.Export.JpegQuality);
        var webp = Quality("SettingsWebpQuality", current.Export.WebpQuality);
        var avif = Quality("SettingsAvifQuality", current.Export.AvifQuality);
        var jxl = Quality("SettingsJpegXlQuality", current.Export.JpegXlQuality);
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(20) };
        void Heading(string text) => body.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        // Native language names, so the list stays readable whatever the current language is.
        var languages = Languages.Supported.Where(l => LanguageService.IsAvailable(l.Code)).ToArray();
        var language = new ComboBox { Name = "SettingsLanguage", ItemsSource = languages.Select(l => l.NativeName).ToArray(),
            SelectedIndex = Array.FindIndex(languages, l => l.Code == LanguageService.Current) };
        SettingsFieldLayout.SizeChoice(language, (string[])language.ItemsSource!);
        Heading(L.T("settings.sectionLanguage")); body.Children.Add(language);
        Heading(L.T("update.title")); body.Children.Add(updates);
        Heading(L.T("settings.sectionScreen")); body.Children.Add(toolbar); body.Children.Add(status);
        Heading(L.T("settings.sectionViewing")); body.Children.Add(smooth);
        var viewer = new ViewerPreferencesForm(body, current.Viewer);
        Heading(L.T("settings.sectionExport"));
        body.Children.Add(new TextBlock { Text = L.T("settings.qualityNote"), TextWrapping = TextWrapping.Wrap });
        foreach (var (label, control) in new[] { ("JPEG", jpeg), ("WebP", webp), ("AVIF", avif), ("JPEG XL", jxl) })
            body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
                Children = { new TextBlock { Text = label, Width = 70, VerticalAlignment = VerticalAlignment.Center }, control } });
        var encoding = new ExportPreferencesForm(body, current.Export.Options);
        if (!canSave) body.Children.Add(new TextBlock { Name = "SettingsNotice", Text = L.T("settings.sessionOnly"), TextWrapping = TextWrapping.Wrap });
        if (filePath is not null) body.Children.Add(new TextBlock { Text = L.F("settings.location", filePath), FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        var reset = new Button { Name = "SettingsReset", Content = L.T("settings.reset"), MinWidth = 80 };
        reset.Click += (_, _) => { toolbar.IsChecked = status.IsChecked = updates.IsChecked = true; smooth.IsChecked = false; jpeg.Value = webp.Value = jxl.Value = 90; avif.Value = 80; viewer.Reset(); encoding.Reset(); };
        var ok = new Button { Name = "SettingsApply", Content = L.T(canSave ? "common.applySave" : "common.applySession"), MinWidth = 112, IsDefault = true };
        var cancel = new Button { Name = "SettingsCancel", Content = L.T("common.cancel"), MinWidth = 80, IsCancel = true };
        ok.Classes.Add("primary"); reset.HorizontalAlignment = HorizontalAlignment.Left;
        ok.Click += (_, _) =>
        {
            if (!viewer.Validate()) return;
            Close(current with
            {
                Appearance = current.Appearance with { ShowToolbar = toolbar.IsChecked == true, ShowStatusBar = status.IsChecked == true,
                    Language = language.SelectedIndex >= 0 ? languages[language.SelectedIndex].Code : current.Appearance.Language },
                Viewer = viewer.Value(smooth.IsChecked == true),
                Updates = current.Updates with { CheckOnStartup = updates.IsChecked == true },
                Export = current.Export with { JpegQuality = (int)(jpeg.Value ?? 90), WebpQuality = (int)(webp.Value ?? 90), AvifQuality = (int)(avif.Value ?? 80), JpegXlQuality = (int)(jxl.Value ?? 90), Options = encoding.Value() },
            });
        };
        cancel.Click += (_, _) => Close(null);
        var grid = new Grid { RowDefinitions = new("*,Auto") };
        grid.Children.Add(new ScrollViewer { Content = body });
        var buttons = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(20, 8, 20, 16) };
        buttons.Children.Add(reset);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ok, cancel } };
        Grid.SetColumn(right, 1); buttons.Children.Add(right); Grid.SetRow(buttons, 1); grid.Children.Add(buttons);
        Content = grid;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(null); } };
    }

    public static Task<PicviumSettings?> ShowAsync(Window owner, PicviumSettings current, bool canSave, string? filePath)
        => new SettingsWindow(current, canSave, filePath).ShowDialog<PicviumSettings?>(owner);
}
