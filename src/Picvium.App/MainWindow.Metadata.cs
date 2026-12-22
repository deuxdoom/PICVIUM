using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Picvium.Core.Imaging;
using Picvium.Core.Viewing;
using Picvium.Imaging;
using Path = Avalonia.Controls.Shapes.Path;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow
{
    private bool _showMetadata;
    private FileInformation? _metadataShownInfo;
    private ImagePixelSize _metadataShownSize;
    private readonly Dictionary<string, (Grid Row, SelectableTextBlock Value, string LabelKey)> _metadataFields = [];
    private readonly List<(Expander Section, StackPanel Rows)> _metadataSections = [];
    private Expander _metadataGps = null!;
    private string? _metadataLanguage;
    private TextBox _metadataSearch = null!;
    private Button _metadataMap = null!, _metadataEdit = null!, _metadataAll = null!;
    private Button _metadataClose = null!;

    private void InitializeMetadata()
    {
        var layout = new Grid { RowDefinitions = new("Auto,Auto,*") };
        var heading = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(12, 4, 8, 4) };
        heading.Children.Add(Loc.Bind(new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, TextBlock.TextProperty, "meta.title"));
        var closeIcon = new Path { Name = "MetadataCloseIcon", Width = 20, Height = 20, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round,
            Data = (Geometry?)this.FindResource("WindowCloseGeometry"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        closeIcon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, this.GetResourceObservable("TextPrimary"));
        var close = new Button { Name = "MetadataClose", Content = closeIcon, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        close.Classes.Add("quiet");
        Loc.SetName(close, "meta.closeName");
        _metadataClose = close;
        close.Click += async (_, _) => await ExecuteActionAsync("panel.metadata");
        Grid.SetColumn(close, 1); heading.Children.Add(close); layout.Children.Add(heading);
        _metadataSearch = new TextBox { Name = "MetadataSearch", Margin = new Thickness(12, 4, 12, 12) };
        Loc.SetKey(_metadataSearch, "meta.search");
        Loc.SetName(_metadataSearch, "meta.searchName");
        _metadataSearch.TextChanged += (_, _) => FilterMetadata();
        Grid.SetRow(_metadataSearch, 1); layout.Children.Add(_metadataSearch);
        var body = new StackPanel { Margin = new Thickness(12, 0, 12, 12), Spacing = 8 };
        Expander Section(string name, string label, bool expanded, params (string Key, string Label)[] fields)
        {
            var rows = new StackPanel { Spacing = 4 };
            foreach (var (key, text) in fields)
            {
                var row = new Grid { ColumnDefinitions = new("96,*"), MinHeight = 20 };
                var labelBlock = Loc.Bind(new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }, TextBlock.TextProperty, text);
                labelBlock.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
                var value = new SelectableTextBlock { Name = "Metadata" + key + "Value", Text = "-", FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                Loc.SetName(value, text);
                Grid.SetColumn(value, 1); row.Children.Add(labelBlock); row.Children.Add(value); rows.Children.Add(row);
                _metadataFields.Add(key, (row, value, text));
            }
            var expander = new Expander { Name = name, Header = Loc.Bind(new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, TextBlock.TextProperty, label), Content = rows, IsExpanded = expanded, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            expander.Classes.Add("metadataSection");
            _metadataSections.Add((expander, rows)); body.Children.Add(expander); return expander;
        }
        Section("MetadataCamera", "meta.section.camera", true,
            ("Make", "meta.make"), ("Model", "meta.model"), ("Lens", "meta.lens"), ("Exposure", "meta.exposure"), ("Aperture", "meta.aperture"),
            ("Iso", "meta.iso"), ("Focal", "meta.focal"), ("Bias", "meta.bias"), ("Flash", "meta.flash"), ("Program", "meta.program"), ("Metering", "meta.metering"), ("WhiteBalance", "meta.whiteBalance"));
        Section("MetadataImage", "meta.section.image", true,
            ("Captured", "meta.captured"), ("Digitized", "meta.digitized"), ("Software", "meta.software"), ("Orientation", "meta.orientation"),
            ("ColorSpace", "meta.colorSpace"), ("NativeColor", "meta.nativeColor"), ("Icc", "meta.icc"));
        Section("MetadataDescription", "meta.section.description", true,
            ("Title", "meta.descriptionTitle"), ("Keywords", "meta.keywords"), ("Rating", "meta.rating"));
        _metadataEdit = new Button { Name = "MetadataEdit", Content = Loc.Bind(new TextBlock { TextWrapping = TextWrapping.Wrap }, TextBlock.TextProperty, "meta.edit") };
        _metadataEdit.Click += async (_, _) => await EditMetadataAsync(); body.Children.Add(_metadataEdit);
        _metadataGps = Section("MetadataGps", "meta.section.gps", false,
            ("Latitude", "meta.latitude"), ("Longitude", "meta.longitude"), ("Altitude", "meta.altitude"));
        ((StackPanel)_metadataGps.Content!).IsVisible = false;
        _metadataGps.PropertyChanged += (_, e) =>
        {
            if (e.Property != Expander.IsExpandedProperty) return;
            ((StackPanel)_metadataGps.Content!).IsVisible = _metadataGps.IsExpanded;
            UpdateGpsValues();
            FilterMetadata();
        };
        _metadataMap = new Button { Name = "MetadataMap", Content = Loc.Bind(new TextBlock { TextWrapping = TextWrapping.Wrap }, TextBlock.TextProperty, "meta.openMap") };
        _metadataMap.Click += async (_, _) =>
        {
            if (_metadataShownInfo?.Source.Metadata is not { Latitude: { } lat, Longitude: { } lon }) return;
            var uri = new Uri(FormattableString.Invariant($"https://www.openstreetmap.org/?mlat={lat:0.000000}&mlon={lon:0.000000}#map=16/{lat:0.000000}/{lon:0.000000}"));
            await Platform.DesktopShell.OpenUri(this, uri);
        };
        ((StackPanel)_metadataGps.Content!).Children.Add(_metadataMap);
        Section("MetadataFile", "meta.section.file", true,
            ("Path", "meta.path"), ("Format", "meta.format"), ("Bytes", "meta.bytes"), ("SourceSize", "meta.sourceSize"), ("DisplaySize", "meta.displaySize"),
            ("Depth", "meta.depth"), ("Created", "meta.created"), ("Modified", "meta.modified"));
        _metadataAll = new Button { Name = "MetadataAllTags", Content = Loc.Bind(new TextBlock { TextWrapping = TextWrapping.Wrap }, TextBlock.TextProperty, "meta.allTags") };
        _metadataAll.Click += async (_, _) =>
        {
            var dialog = new MetadataTagsWindow(_metadataShownInfo?.Source.Metadata?.Descriptive?.Tags ?? []);
            EditorAppearance.Inherit(dialog, this); await dialog.ShowDialog(this);
        }; body.Children.Add(_metadataAll);
        var scroll = new ScrollViewer { Name = "MetadataScroll", Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2); layout.Children.Add(scroll); MetadataHost.Child = layout;
        ViewerLayout.SizeChanged += (_, _) => UpdateMetadataLayout();
        UpdateMetadataLayout();
    }

    private void ToggleMetadata()
    {
        _showMetadata = !_showMetadata;
        PreferencesChanged();
        UpdateMetadataLayout();
        RefreshActionControls();
    }

    private void UpdateMetadataLayout()
    {
        MetadataHost.IsVisible = _showMetadata && !IsFullScreen;
        // Preserve a useful canvas at the minimum window width without hiding the requested panel.
        MetadataHost.Width = Math.Clamp(ViewerLayout.Bounds.Width * 0.29, 260, 340);
        MetadataButton.Background = _showMetadata ? (IBrush?)this.FindResource("Selected") : Brushes.Transparent;
    }

    private void UpdateMetadata()
    {
        if (_metadataFields.Count == 0) return;
        var info = _fileInformation;
        _metadataEdit.IsEnabled = CanEditMetadata(info);
        if (ReferenceEquals(info, _metadataShownInfo) && _metadataShownSize == _imageSize && _metadataLanguage == LanguageService.Current) return;
        _metadataLanguage = LanguageService.Current;
        if (!ReferenceEquals(info, _metadataShownInfo))
        {
            _metadataGps.IsExpanded = false; // every file/page starts private, including a same-path reload
            _metadataSearch.Text = "";
        }
        _metadataShownInfo = info; _metadataShownSize = _imageSize;
        void Set(string key, string? value) => _metadataFields[key].Value.Text = string.IsNullOrWhiteSpace(value) ? "-" : value;
        string? Number(double? n, string unit, string format = "0.###") => n?.ToString(format, CultureInfo.InvariantCulture) + (n is null ? null : unit);
        var m = info?.Source.Metadata;
        Set("Title", m?.Descriptive?.Title); Set("Keywords", m?.Descriptive is { } d ? string.Join(", ", d.Keywords) : null);
        Set("Rating", m?.Descriptive?.Rating?.ToString(CultureInfo.InvariantCulture));
        _metadataEdit.IsEnabled = CanEditMetadata(info);
        _metadataAll.IsEnabled = m?.Descriptive?.Tags.Count > 0;
        Set("Make", m?.Make); Set("Model", m?.Model); Set("Lens", m?.Lens); Set("Exposure", m?.Exposure);
        Set("Aperture", m?.Aperture is { } f ? "f/" + f.ToString("0.##", CultureInfo.InvariantCulture) : null);
        Set("Iso", m?.Iso?.ToString(CultureInfo.InvariantCulture)); Set("Focal", Number(m?.FocalLength, " mm")); Set("Bias", Number(m?.ExposureBias, " eV", "0.00"));
        Set("Flash", m?.Flash is { } flash ? $"{L.T((flash & 1) != 0 ? "meta.flashFired" : "meta.flashNotFired")} (EXIF 0x{flash:X2})" : null);
        Set("Program", EnumText(m?.ExposureProgram, "meta.program", 8));
        Set("Metering", m?.MeteringMode switch { <= 6 and var v => L.T("meta.metering" + v), 255 => L.T("meta.metering255"), { } v => $"EXIF {v}", _ => null });
        Set("WhiteBalance", EnumText(m?.WhiteBalance, "meta.whiteBalance", 1));
        Set("Captured", CaptureText(info?.Source.CapturedAt, info?.Source.CapturedOffset)); Set("Digitized", CaptureText(m?.DigitizedAt, m?.DigitizedOffset));
        Set("Software", m?.Software); Set("Orientation", m?.Orientation is { } orientation ? L.F("meta.orientationCorrected", orientation) : null);
        Set("ColorSpace", m?.ExifColorSpace switch { 1 => "sRGB", 65535 => L.T("meta.uncalibrated"), { } v => $"EXIF {v}", _ => null });
        Set("NativeColor", m?.NativeColorSpace); Set("Icc", m?.IccDescription);
        UpdateGpsValues();
        Set("Path", info?.Path); Set("Format", info is null ? null : FormatName(info));
        Set("Bytes", info is null ? null : L.F("meta.bytesValue", ImageInfoText.FileSize(info.Bytes), ImageInfoText.ExactBytes(info.Bytes)));
        Set("SourceSize", m is null ? null : $"{m.SourceWidth} × {m.SourceHeight}");
        Set("DisplaySize", info is null ? null : $"{_imageSize.Width} × {_imageSize.Height}");
        Set("Depth", info is null ? null : DepthText(info));
        Set("Created", info?.Dates.CreatedAt is { } created ? FileDate(created, true) : null); Set("Modified", info?.Dates.ModifiedAt is { } modified ? FileDate(modified, true) : null);
        FilterMetadata();
    }

    private static string? CaptureText(DateTime? date, TimeSpan? offset)
        => date is not { } d ? null : offset is { } zone ? ImageInfoText.Date(new DateTimeOffset(d, zone), true) : L.F("meta.noZone", ImageInfoText.Date(d));
    private static string? EnumText(ushort? number, string prefix, int last)
        => number is not { } n ? null : n <= last ? L.T(prefix + n) : $"EXIF {n}";

    private void UpdateGpsValues()
    {
        var m = _metadataGps.IsExpanded ? _metadataShownInfo?.Source.Metadata : null;
        _metadataMap.IsEnabled = m?.Latitude is not null && m.Longitude is not null;
        _metadataFields["Latitude"].Value.Text = m?.Latitude?.ToString("0.000000", CultureInfo.InvariantCulture) + (m?.Latitude is null ? "-" : "°");
        _metadataFields["Longitude"].Value.Text = m?.Longitude?.ToString("0.000000", CultureInfo.InvariantCulture) + (m?.Longitude is null ? "-" : "°");
        _metadataFields["Altitude"].Value.Text = m?.Altitude?.ToString("0.###", CultureInfo.InvariantCulture) + (m?.Altitude is null ? "-" : " m");
    }

    private void FilterMetadata()
    {
        var search = _metadataSearch.Text?.Trim() ?? "";
        foreach (var (_, (row, value, labelKey)) in _metadataFields)
            row.IsVisible = search.Length == 0 || L.T(labelKey).Contains(search, StringComparison.OrdinalIgnoreCase) || value.Text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
        foreach (var (section, rows) in _metadataSections) section.IsVisible = search.Length == 0 || rows.Children.Any(r => r.IsVisible);
        // Filtering never expands GPS or exposes a location in the heading/search result.
    }
}
