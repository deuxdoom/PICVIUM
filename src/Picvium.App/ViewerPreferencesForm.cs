using Avalonia.Controls;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Settings;

namespace Picvium.App;

internal sealed class ViewerPreferencesForm
{
    private readonly Dictionary<string, ComboBox> _choices = [];
    private readonly Dictionary<string, CheckBox> _flags = [];
    private readonly TextBox _color;
    private readonly NumericUpDown _seconds;
    private readonly ViewerSettings _original;

    internal ViewerPreferencesForm(StackPanel body, ViewerSettings current)
    {
        _original = current;
        void Choice(string key, int selected, int count)
        {
            body.Children.Add(new TextBlock { Text = L.T("settings." + key), TextWrapping = TextWrapping.Wrap });
            var labels = Enumerable.Range(0, count).Select(i => L.T($"settings.{key}{i}")).ToArray();
            var box = new ComboBox { Name = "Settings" + key, ItemsSource = labels, SelectedIndex = selected };
            SettingsFieldLayout.SizeChoice(box, labels);
            _choices[key] = box; body.Children.Add(box);
        }
        void Flag(string key, bool selected)
        {
            var box = new CheckBox { Name = "Settings" + key, IsChecked = selected,
                Content = new TextBlock { Text = L.T("settings." + key), TextWrapping = TextWrapping.Wrap } };
            _flags[key] = box; body.Children.Add(box);
        }
        Choice("sort", current.Sort, 6); Flag("descending", current.Descending); Flag("wrap", current.Wrap);
        Choice("background", current.Background, 2);
        body.Children.Add(new TextBlock { Text = L.T("settings.backgroundColor"), TextWrapping = TextWrapping.Wrap });
        _color = new TextBox { Name = "SettingsBackgroundColor", Text = current.BackgroundColor, MaxLength = 7,
            Width = 132, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        body.Children.Add(_color); Flag("dark", current.Dark);
        Choice("openingZoom", current.OpeningZoom, 5); Flag("enlargeSmall", current.EnlargeSmall); Choice("wheel", current.Wheel, 3);
        if (Platform.MonitorColorProfile.IsSupported) Flag("monitorColor", current.MonitorColor);
        Choice("rawMode", current.RawMode, 3); Flag("hideRawJpeg", current.HideRawJpeg);
        body.Children.Add(new TextBlock { Text = L.T("settings.slideshow"), FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock { Text = L.T("settings.slideSeconds"), TextWrapping = TextWrapping.Wrap });
        _seconds = new NumericUpDown { Name = "SettingsSlideSeconds", Minimum = 1, Maximum = 3600, Value = current.SlideSeconds, FormatString = "0",
            Width = 120, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        body.Children.Add(_seconds); Flag("slideRandom", current.SlideRandom); Flag("slideRepeat", current.SlideRepeat); Flag("slideFullScreen", current.SlideFullScreen);
    }

    internal ViewerSettings Value(bool smooth)
    {
        int Choice(string key) => Math.Max(0, _choices[key].SelectedIndex);
        bool Flag(string key) => _flags.TryGetValue(key, out var box) && box.IsChecked == true;
        var color = _color.Text?.Trim();
        return _original with { Smooth = smooth, Sort = Choice("sort"), Descending = Flag("descending"), Wrap = Flag("wrap"),
            Background = Choice("background"), BackgroundColor = color is { Length: 7 } && color[0] == '#' && Color.TryParse(color, out _) ? color : "#EDEDED",
            Dark = Flag("dark"), OpeningZoom = Choice("openingZoom"), EnlargeSmall = Flag("enlargeSmall"), Wheel = Choice("wheel"),
            MonitorColor = Flag("monitorColor"), RawMode = Choice("rawMode"), HideRawJpeg = Flag("hideRawJpeg"), SlideSeconds = (int)(_seconds.Value ?? 5),
            SlideRandom = Flag("slideRandom"), SlideRepeat = Flag("slideRepeat"), SlideFullScreen = Flag("slideFullScreen") };
    }

    internal void Reset()
    {
        foreach (var box in _choices.Values) box.SelectedIndex = 0;
        foreach (var (key, box) in _flags) box.IsChecked = key == "slideFullScreen";
        _color.Text = "#EDEDED"; _seconds.Value = 5;
    }
}
