using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Markup.Xaml.Styling;

namespace Picvium.App;

public partial class MainWindow
{
    private ResourceInclude? _viewerDarkTokens;
    private Avalonia.Media.Imaging.Bitmap? _lightWordmark, _darkWordmark;
    private bool _wordmarkLifetime;
    private void ApplyViewerAppearance()
    {
        var dark = _preferences.Viewer.Dark;
        if (!_wordmarkLifetime)
        {
            _wordmarkLifetime = true;
            Closed += (_, _) => { ViewerWordmark.Source = null; _lightWordmark?.Dispose(); _darkWordmark?.Dispose(); };
        }
        Avalonia.Media.Imaging.Bitmap Wordmark(string suffix)
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://Picvium/Assets/picvium-wordmark{suffix}-320.png"));
            return new Avalonia.Media.Imaging.Bitmap(stream);
        }
        ViewerWordmark.Source = dark ? (_darkWordmark ??= Wordmark("-dark")) : (_lightWordmark ??= Wordmark(""));
        RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (dark && _viewerDarkTokens is null)
        {
            _viewerDarkTokens = new ResourceInclude(new Uri("avares://Picvium/")) { Source = new Uri("avares://Picvium/Styles/EditorGraphiteTokens.axaml") };
            Resources.MergedDictionaries.Add(_viewerDarkTokens);
        }
        else if (!dark && _viewerDarkTokens is not null)
        { Resources.MergedDictionaries.Remove(_viewerDarkTokens); _viewerDarkTokens = null; }
        ApplyViewerBackground();
    }

    private void ApplyViewerBackground()
    {
        var settings = _preferences.Viewer;
        if (settings.Background == 0)
        {
            ViewerHost.Background = new SolidColorBrush(settings.BackgroundColor != "#EDEDED" ? Color.Parse(settings.BackgroundColor)
                : IsFullScreen ? Color.Parse("#0B0F14") : settings.Dark ? Color.Parse("#383B40") : Color.Parse(settings.BackgroundColor));
            return;
        }
        var drawing = new DrawingGroup();
        var background = new SolidColorBrush(Color.Parse(settings.Dark ? "#1B1B1B" : "#EEEEEE"));
        var tile = new SolidColorBrush(Color.Parse(settings.Dark ? "#292929" : "#CCCCCC"));
        drawing.Children.Add(new GeometryDrawing { Brush = background, Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) });
        drawing.Children.Add(new GeometryDrawing { Brush = tile, Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8)) });
        drawing.Children.Add(new GeometryDrawing { Brush = tile, Geometry = new RectangleGeometry(new Rect(8, 8, 8, 8)) });
        ViewerHost.Background = new DrawingBrush { Drawing = drawing, TileMode = TileMode.Tile,
            DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute), Stretch = Stretch.None };
    }

    private void ApplyOpeningZoom()
    {
        switch (_preferences.Viewer.OpeningZoom)
        {
            case 1: ResetView(); break;
            case 2: ResetView(fitPdfWidth: IsPdfPageView); _viewerWidthFit = !IsPdfPageView; break;
            case 3: ResetView(); _fitMode = false; _zoom = 1; break;
            case 4: _offset = default; _pdfWidthFit = _pdfWidthAtTop = _viewerWidthFit = false; _fitMode = false; _zoom = _zoom > 0 ? _zoom : 1; break;
            default: ResetView(fitPdfWidth: IsPdfPageView); break;
        }
    }
}
