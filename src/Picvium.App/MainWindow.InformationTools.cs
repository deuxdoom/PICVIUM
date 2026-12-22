using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

public partial class MainWindow
{
    private bool _showPixelInspector, _showExifOverlay;
    private Point? _inspectedPoint;
    private void InitializeInformationTools()
    {
        ViewerHost.PointerMoved+=(_,e) => UpdatePixelInspector(e.GetPosition(ViewerHost));
        ViewerHost.PointerExited+=(_,_) => HidePixelInspector();
    }
    private async Task ShowHistogramAsync()
    {
        if (_shownPath is not { } path || !HasImage) return;
        using var sourceLease=LeaseSource(path);
        var window=new HistogramWindow(path,_pageIndex,_quickPreview); EditorAppearance.Inherit(window,this); await window.ShowDialog(this);
    }
    private void TogglePixelInspector()
    { _showPixelInspector=!_showPixelInspector; HidePixelInspector(); RefreshActionControls(); }
    private void ToggleExifOverlay()
    { _showExifOverlay=!_showExifOverlay; UpdateInformationTools(); RefreshActionControls(); }
    private void UpdateInformationTools()
    {
        ExifOverlay.IsVisible=HasImage && IsFullScreen && _showExifOverlay;
        if (!HasImage) HidePixelInspector(); else RefreshPixelInspector();
        if (!ExifOverlay.IsVisible || _fileInformation is not { } info) return;
        var m=info.Source.Metadata;
        var camera=string.Join(" ",new[]{m?.Make,m?.Model,m?.Lens}.Where(v=>!string.IsNullOrWhiteSpace(v)));
        var exposure=string.Join(" · ",new[]{m?.Exposure,m?.Aperture is { } f ? $"f/{f:0.##}" : null,m?.Iso is { } iso ? $"ISO {iso}" : null,m?.FocalLength is { } focal ? $"{focal:0.#} mm" : null}.Where(v=>v is not null));
        ExifOverlayText.Text=string.Join(Environment.NewLine,new[]{System.IO.Path.GetFileName(info.Path),$"{_imageSize.Width} × {_imageSize.Height} · {FormatName(info)}",camera,exposure,CaptureText(info.Source.CapturedAt,info.Source.CapturedOffset)}.Where(v=>!string.IsNullOrWhiteSpace(v)));
    }
    private void HidePixelInspector()
    {
        _inspectedPoint = null;
        PixelInspector.IsVisible = false;
    }
    private void RefreshPixelInspector()
    {
        if (_inspectedPoint is { } point) UpdatePixelInspector(point);
    }
    internal void UpdatePixelInspector(Point point)
    {
        PixelInspector.IsVisible=false;
        if (!_showPixelInspector || !HasImage || Viewer.Source is not WriteableBitmap bitmap) return;
        _inspectedPoint = point;
        var display=DisplayedImageSize(_zoom);
        if (display.IsEmpty) return;
        var left=(Viewport.Width-display.Width)/2+_offset.X; var top=(Viewport.Height-display.Height)/2+_offset.Y;
        var x=(int)Math.Floor((point.X-left)/display.Width*bitmap.PixelSize.Width); var y=(int)Math.Floor((point.Y-top)/display.Height*bitmap.PixelSize.Height);
        if (x<0 || y<0 || x>=bitmap.PixelSize.Width || y>=bitmap.PixelSize.Height) return;
        using var buffer=bitmap.Lock(); var pixel=buffer.Address+(nint)y*buffer.RowBytes+x*4;
        var b=Marshal.ReadByte(pixel); var g=Marshal.ReadByte(pixel+1); var r=Marshal.ReadByte(pixel+2); var a=Marshal.ReadByte(pixel+3);
        PixelInspectorText.Text=L.F("viewer.pixelValue",x,y,r,g,b,a,$"#{r:X2}{g:X2}{b:X2}{a:X2}"); PixelInspector.IsVisible=true;
    }
}
