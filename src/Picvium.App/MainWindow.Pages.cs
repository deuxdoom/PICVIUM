using Avalonia.Threading;

namespace Picvium.App;

public partial class MainWindow
{
    private IDisposable? _pageHintDismissal;
    private IDisposable? _pageHintCollapse;
    private bool _pageHintFullScreen;

    // Teach navigation once on opening a document or changing display mode, never on every page turn.
    // The overlay does not participate in hit testing or take keyboard focus.
    private void ShowPageHint()
    {
        HidePageHint();
        if (_windowClosed || !HasImage || _pageCount <= 1)
            return;
        PageNavigationHint.IsVisible = true;
        PageNavigationHint.Opacity = 1;
        _pageHintDismissal = DispatcherTimer.RunOnce(() =>
        {
            _pageHintDismissal = null;
            PageNavigationHint.Opacity = 0;
            _pageHintCollapse = DispatcherTimer.RunOnce(HidePageHint, TimeSpan.FromMilliseconds(400));
        }, TimeSpan.FromSeconds(3));
    }

    private void HidePageHint()
    {
        _pageHintDismissal?.Dispose();
        _pageHintDismissal = null;
        _pageHintCollapse?.Dispose();
        _pageHintCollapse = null;
        PageNavigationHint.IsVisible = false;
        PageNavigationHint.Opacity = 0;
    }

    private void UpdatePageHintDisplayMode()
    {
        if (_pageHintFullScreen == IsFullScreen) return;
        _pageHintFullScreen = IsFullScreen;
        ShowPageHint();
    }
}
