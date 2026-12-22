using Avalonia.Threading;
using Picvium.Core.Viewing;

namespace Picvium.App;

public partial class MainWindow
{
    private IDisposable? _zoomHintDismissal;

    private void ShowZoomHint()
    {
        HideZoomHint();
        if (_windowClosed || !IsFullScreen || !HasImage) return;
        ZoomHintText.Text = ImageInfoText.Zoom(_zoom);
        ZoomHint.IsVisible = true;
        _zoomHintDismissal = DispatcherTimer.RunOnce(HideZoomHint, TimeSpan.FromSeconds(2));
    }

    private void HideZoomHint()
    {
        _zoomHintDismissal?.Dispose();
        _zoomHintDismissal = null;
        ZoomHint.IsVisible = false;
    }
}
