using Avalonia.Controls;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Imaging;

namespace Picvium.App;

internal sealed class ExportPreferencesForm
{
    private readonly CheckBox _metadata, _progressive, _animation;
    private readonly ComboBox _sampling;
    private readonly NumericUpDown _compression;
    private readonly ImageSaveOptions _original;
    internal ExportPreferencesForm(StackPanel body, ImageSaveOptions options)
    {
        _original = options;
        CheckBox Flag(string key, bool value)
        { var control = new CheckBox { Content = new TextBlock { Text = L.T(key), TextWrapping = TextWrapping.Wrap }, IsChecked = value }; body.Children.Add(control); return control; }
        _metadata = Flag("export.keepMetadata", options.PreserveMetadata); _progressive = Flag("export.jpegProgressive", options.JpegProgressive);
        body.Children.Add(new TextBlock { Text = L.T("export.jpegSampling"), TextWrapping = TextWrapping.Wrap });
        _sampling = new ComboBox { Name = "SettingsJpegSampling", ItemsSource = new[] { L.T("export.samplingAuto"), "4:4:4", "4:2:2", "4:2:0" }, SelectedIndex = options.JpegSubsampling };
        SettingsFieldLayout.SizeChoice(_sampling, (string[])_sampling.ItemsSource!);
        body.Children.Add(_sampling); body.Children.Add(new TextBlock { Text = L.T("export.pngCompression"), TextWrapping = TextWrapping.Wrap });
        _compression = new NumericUpDown { Name = "SettingsPngCompression", Minimum = 0, Maximum = 9, Value = options.PngCompression, FormatString = "0",
            Width = 110, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }; body.Children.Add(_compression);
        _animation = Flag("export.keepAnimation", options.PreserveAnimation);
    }
    internal ImageSaveOptions Value() => _original with { PreserveMetadata = _metadata.IsChecked == true, JpegProgressive = _progressive.IsChecked == true,
        JpegSubsampling = Math.Max(0, _sampling.SelectedIndex), PngCompression = (int)(_compression.Value ?? 6), PreserveAnimation = _animation.IsChecked == true };
    internal void Reset() { _metadata.IsChecked = true; _progressive.IsChecked = _animation.IsChecked = false; _sampling.SelectedIndex = 0; _compression.Value = 6; }
}
