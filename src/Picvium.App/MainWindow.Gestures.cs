using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Picvium.Core.Viewing;

namespace Picvium.App;

public partial class MainWindow
{
    private double _pinchStartZoom;
    private readonly Dictionary<int, Point> _touchContacts = [];
    private Point? _touchCenter;

    private void InitializeViewerGestures()
    {
        ViewerHost.GestureRecognizers.Add(new PinchGestureRecognizer());
        ViewerHost.Pinch += (_, e) =>
        {
            if (_quickSelectionOrigin is not null || !HasImage || !double.IsFinite(e.Scale) || e.Scale <= 0) return;
            if (_pinchStartZoom <= 0) _pinchStartZoom = _zoom;
            SetZoom(_pinchStartZoom * e.Scale, AnchorAt(e.ScaleOrigin));
            e.Handled = true;
        };
        ViewerHost.PinchEnded += (_, _) => _pinchStartZoom = 0;
        ViewerHost.PointerTouchPadGestureMagnify += (_, e) =>
        {
            if (_quickSelectionOrigin is not null || !HasImage || !double.IsFinite(e.Delta.X)) return;
            SetZoom(_zoom * Math.Clamp(1 + e.Delta.X, 0.1, 10), AnchorAt(e.GetPosition(ViewerHost)));
            e.Handled = true;
        };
        void Touch(PointerEventArgs e, bool remove)
        {
            if (e.Pointer.Type != PointerType.Touch) return;
            if (remove) _touchContacts.Remove(e.Pointer.Id);
            else _touchContacts[e.Pointer.Id] = e.GetPosition(ViewerHost);
            if (_touchContacts.Count == 2)
            {
                var points = _touchContacts.Values.ToArray();
                var center = new Point((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2);
                if (_touchCenter is { } previous) PanViewer(center.X - previous.X, center.Y - previous.Y);
                _touchCenter = center;
            }
            else _touchCenter = null;
        }
        ViewerHost.AddHandler(PointerPressedEvent, (_, e) => Touch(e, false), RoutingStrategies.Tunnel, true);
        ViewerHost.AddHandler(PointerMovedEvent, (_, e) => Touch(e, false), RoutingStrategies.Tunnel, true);
        ViewerHost.AddHandler(PointerReleasedEvent, (_, e) => Touch(e, true), RoutingStrategies.Tunnel, true);
        Deactivated += (_, _) => { _touchContacts.Clear(); _touchCenter = null; _pinchStartZoom = 0; };
    }

    private void PanViewer(double x, double y)
    {
        if (_quickSelectionOrigin is not null || !HasImage || !double.IsFinite(x) || !double.IsFinite(y)) return;
        _pdfWidthAtTop = false;
        _offset = ViewZoom.ClampPan(new DipVector(_offset.X + x, _offset.Y + y), DisplayedImageSize(_zoom), Viewport);
        _pan.X = _offset.X; _pan.Y = _offset.Y;
        UpdatePdfDetail();
    }
}
