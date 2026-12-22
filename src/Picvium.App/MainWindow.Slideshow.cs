using Avalonia.Controls;
using Avalonia.Threading;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Viewing;

namespace Picvium.App;

public partial class MainWindow
{
    private readonly DispatcherTimer _slideTimer = new();
    private SlideshowSequence? _slideshow;
    private bool _slidePaused, _slideEnteredFullScreen, _slideKeepsAwake;
    private void InitializeSlideshow()
    {
        _slideTimer.Tick += async (_, _) =>
        {
            _slideTimer.Stop();
            if (_slideshow is null || _slidePaused || _windowClosed || _viewerSuspended) return;
            if (_openRequest is not null || _folderRequest is not null || _saveRequest is not null || _editorOpening
                || _fileOperation || _pickerOpen || AnyCommandMenuOpen || OwnedWindows.Any()) { ScheduleSlide(); return; }
            var target = _folder is { Count: > 1 } folder ? _slideshow.NextAvailable(folder) : null;
            if (target is null) { StopSlideshow(); ShowStatus(L.T("slide.finished"), autoDismiss: true); return; }
            await LoadAsync(target, null, navigating: true);
        };
        Closed += (_, _) => { _slideTimer.Stop(); _slideshow = null; KeepSlideshowAwake(); };
    }
    /// <summary>A playing slideshow gets no input, so the display would turn off; every other state releases it.</summary>
    private void KeepSlideshowAwake()
    {
        var awake = _slideshow is not null && !_slidePaused && !_windowClosed && !_viewerSuspended && WindowState != WindowState.Minimized;
        if (awake == _slideKeepsAwake) return;
        _slideKeepsAwake = awake;
        DisplayWake.Keep(awake);
    }
    private void StartSlideshow()
    {
        if (_shownPath is not { } current || _folder is not { Count: > 1 } folder) return;
        StopSlideshow();
        var options = _preferences.Viewer;
        _slideshow = new(folder.Paths, current, options.SlideRandom, options.SlideRepeat);
        _slidePaused = false;
        _slideEnteredFullScreen = options.SlideFullScreen && !IsFullScreen;
        if (_slideEnteredFullScreen) ToggleFullScreen();
        ScheduleSlide(); RefreshActionControls();
        ShowStatus(L.T("slide.started"), autoDismiss: true);
    }
    private void ScheduleSlide()
    {
        _slideTimer.Stop();
        KeepSlideshowAwake();
        if (_slideshow is null || _slidePaused || _windowClosed || _viewerSuspended) return;
        _slideTimer.Interval = TimeSpan.FromSeconds(_preferences.Viewer.SlideSeconds);
        _slideTimer.Start();
    }
    private void PauseSlideshow()
    {
        if (_slideshow is null) return;
        _slidePaused = !_slidePaused; ScheduleSlide(); RefreshActionControls();
        ShowStatus(L.T(_slidePaused ? "slide.paused" : "slide.resumed"), autoDismiss: true);
    }
    private void StopSlideshow()
    {
        _slideTimer.Stop(); _slideshow = null; _slidePaused = false;
        KeepSlideshowAwake();
        if (_slideEnteredFullScreen && IsFullScreen && !_windowClosed) ToggleFullScreen();
        _slideEnteredFullScreen = false;
        if (!_windowClosed) RefreshActionControls();
    }
}
