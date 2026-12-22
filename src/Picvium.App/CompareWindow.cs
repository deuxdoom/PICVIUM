using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.App.Localization;
using Picvium.Imaging;

namespace Picvium.App;

internal sealed class CompareWindow : Window
{
    private sealed class Pane(string path)
    {
        internal string Path { get; } = path;
        internal Canvas Canvas { get; } = new() { ClipToBounds = true, Background = Brushes.Transparent };
        internal Image Image { get; } = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
        internal TextBlock Label { get; } = new() { Text = System.IO.Path.GetFileName(path), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), FontSize = 12 };
        internal Bitmap? Bitmap;
    }
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Pane[] _panes;
    private bool _closed;
    private double _factor = 1;
    private Point _center = new(.5,.5);
    private Point? _drag;
    private Point _dragCenter;
    private readonly TextBlock _zoom = new();
    internal double ZoomFactor => _factor;
    internal Point Center => _center;
    internal int LoadedCount => _panes.Count(p => p.Bitmap is not null);
    internal CompareWindow(IReadOnlyList<string> paths)
    {
        if (paths.Count is < 2 or > 4) throw new ArgumentException("Comparison requires two to four images.");
        Name = "CompareWindow"; Title = L.T("compare.title"); Width = 1200; Height = 760; MinWidth = 640; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Bind(BackgroundProperty, this.GetResourceObservable("Background")); Bind(ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        _panes = paths.Select(path => new Pane(path)).ToArray();
        var root = new Grid { RowDefinitions = new("Auto,*,Auto") };
        var tools = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
        void Tool(string key, Action action) { var button = new Button { Content = MainWindow.CleanActionName(L.T(key)), Margin = new Thickness(4,0) }; button.Click += (_, _) => action(); tools.Children.Add(button); }
        Tool("menu.view.fit", () => SetView(1, new(.5,.5)));
        Tool("menu.view.zoomOut", () => SetView(_factor / 1.25, _center)); Tool("menu.view.zoomIn", () => SetView(_factor * 1.25, _center));
        _zoom.VerticalAlignment = VerticalAlignment.Center; tools.Children.Add(_zoom); root.Children.Add(tools);
        var grid = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new(paths.Count > 2 ? "*,*" : "*") };
        for (var i = 0; i < _panes.Length; i++)
        {
            var pane = _panes[i]; var box = new Grid { RowDefinitions = new("*,Auto"), Margin = new Thickness(2) };
            pane.Canvas.Bind(BackgroundProperty, this.GetResourceObservable("Canvas"));
            RenderOptions.SetBitmapInterpolationMode(pane.Image, BitmapInterpolationMode.HighQuality);
            pane.Canvas.Children.Add(pane.Image); box.Children.Add(pane.Canvas); Grid.SetRow(pane.Label,1); box.Children.Add(pane.Label);
            Grid.SetColumn(box,i%2); Grid.SetRow(box,i/2); grid.Children.Add(box);
            pane.Canvas.SizeChanged += (_, _) => LayoutPanes();
            pane.Canvas.PointerWheelChanged += (_, e) =>
            {
                if (pane.Bitmap is null || e.Delta.Y == 0 || _drag is not null) return;
                var point = e.GetPosition(pane.Canvas); var display = Display(pane);
                if (display.Width <= 0 || display.Height <= 0) return;
                var next = Math.Clamp(_factor * Math.Pow(1.25,e.Delta.Y),.1,32);
                var dx = point.X-pane.Canvas.Bounds.Width/2; var dy = point.Y-pane.Canvas.Bounds.Height/2; var ratio = next/_factor;
                SetView(next, new(_center.X+dx/display.Width*(1-1/ratio), _center.Y+dy/display.Height*(1-1/ratio))); e.Handled = true;
            };
            pane.Canvas.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(pane.Canvas).Properties.IsLeftButtonPressed || pane.Bitmap is null) return;
                _drag = e.GetPosition(pane.Canvas); _dragCenter = _center; e.Pointer.Capture(pane.Canvas); e.Handled = true;
            };
            pane.Canvas.PointerMoved += (_, e) =>
            {
                if (_drag is not { } start || !ReferenceEquals(e.Pointer.Captured,pane.Canvas) || pane.Bitmap is null) return;
                var display = Display(pane); var delta = e.GetPosition(pane.Canvas)-start;
                if (display.Width <= 0 || display.Height <= 0) return;
                SetView(_factor, new(_dragCenter.X-delta.X/display.Width, _dragCenter.Y-delta.Y/display.Height));
            };
            pane.Canvas.PointerReleased += (_, e) => { _drag = null; e.Pointer.Capture(null); };
            pane.Canvas.PointerCaptureLost += (_, _) => _drag = null;
        }
        Grid.SetRow(grid,1); root.Children.Add(grid);
        var note = new TextBlock { Text=L.T("compare.help"),Margin=new Thickness(12,6),TextWrapping=TextWrapping.Wrap,FontSize=12 }; Grid.SetRow(note,2); root.Children.Add(note);
        Content = root; Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => { _closed=true; _lifetime.Cancel(); foreach (var pane in _panes) { pane.Image.Source=null; pane.Bitmap?.Dispose(); pane.Bitmap=null; } _lifetime.Dispose(); };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
            if (_drag is not null) return;
            var modifiers = e.KeyModifiers & ~(Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control);
            if (modifiers != KeyModifiers.None && !(modifiers == KeyModifiers.Shift && e.Key == Key.OemPlus)) return;
            switch (e.Key)
            {
                case Key.D0 or Key.NumPad0: SetView(1, new(.5, .5)); break;
                case Key.OemPlus or Key.Add: SetView(_factor * 1.25, _center); break;
                case Key.OemMinus or Key.Subtract: SetView(_factor / 1.25, _center); break;
                default: return;
            }
            e.Handled = true;
        };
        LayoutPanes();
    }
    internal void SetView(double factor, Point center)
    { _factor=Math.Clamp(factor,.1,32); _center=new(Math.Clamp(center.X,0,1),Math.Clamp(center.Y,0,1)); LayoutPanes(); }
    private Size Display(Pane pane)
    {
        var size=pane.Bitmap!.PixelSize; var fit=Math.Min(pane.Canvas.Bounds.Width/size.Width,pane.Canvas.Bounds.Height/size.Height);
        return new(size.Width*fit*_factor,size.Height*fit*_factor);
    }
    private void LayoutPanes()
    {
        _zoom.Text=L.F("compare.zoom",(_factor*100).ToString("0",System.Globalization.CultureInfo.InvariantCulture));
        foreach (var pane in _panes)
        {
            if (pane.Bitmap is null) continue; var display=Display(pane); pane.Image.Width=display.Width; pane.Image.Height=display.Height;
            Canvas.SetLeft(pane.Image,pane.Canvas.Bounds.Width/2-display.Width*_center.X); Canvas.SetTop(pane.Image,pane.Canvas.Bounds.Height/2-display.Height*_center.Y);
        }
    }
    private async Task LoadAsync()
    {
        var token=_lifetime.Token;
        foreach (var pane in _panes)
        {
            try
            {
                // One native worker and four bounded, independently owned 4096-pixel previews.
                var bitmap=await Task.Run(() =>
                {
                    using var decoded=ImageDecoder.DecodeThumbnail(pane.Path,4096,token);
                    var result=new WriteableBitmap(new PixelSize(decoded.Size.Width,decoded.Size.Height),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Unpremul);
                    try { using var pixels=result.Lock(); decoded.CopyBgraTo(pixels.Address,pixels.RowBytes,token); return result; } catch { result.Dispose(); throw; }
                },token);
                if (_closed || token.IsCancellationRequested) { bitmap.Dispose(); return; }
                pane.Bitmap=bitmap; pane.Image.Source=bitmap; pane.Label.Text+=$" · {bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}"; LayoutPanes();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (_closed) return;
                pane.Label.Text = L.F("status.openFailed", System.IO.Path.GetFileName(pane.Path));
                ToolTip.SetTip(pane.Label, ex.Message);
            }
        }
    }
}
