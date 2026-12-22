using Picvium.App.Localization;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private int AnimationStepIndex => !_playPauseShowsPause && _frameRequest is not null && _playback is { } playback
        ? playback.FrameIndex : _displayedAnimationFrame;
    private bool _frameCanStepBack, _frameCanStepForward;

    private Task StepAnimationAsync(int delta)
    {
        if (_playback is not { } playback) return Task.CompletedTask;
        var target = Math.Clamp(AnimationStepIndex + delta, 0, playback.FrameCount - 1);
        Pause(); playback.Seek(target);
        // Like page navigation, let repeat keystrokes supersede a pending decode.
        _ = ShowCurrentFrameAsync();
        RefreshActionControls();
        return Task.CompletedTask;
    }
    private async Task ChooseAnimationSpeedAsync()
    {
        if (_playback is not { } playback) return;
        double[] speeds=[.25,.5,1,1.5,2,4]; var choices=speeds.Select(s=>$"{s:0.##}×").Append(L.T("common.cancel")).ToArray();
        var selected=await ChoiceDialog.ShowAsync(this,L.T("animation.speed"),L.T("animation.speed"),choices,Array.IndexOf(speeds,_animationSpeed),speeds.Length);
        if (selected>=speeds.Length || !ReferenceEquals(_playback,playback)) return;
        var playing=_playPauseShowsPause; _animationSpeed=speeds[selected]; if (playing) Play(); UpdateAnimationPosition();
    }
    private void UpdateAnimationPosition()
    {
        RefreshPixelInspector();
        AnimationFramePosition.IsVisible=_animation is not null;
        AnimationFramePosition.Text=_animation is null ? "" : $"{_displayedAnimationFrame+1}/{_animation.FrameCount} · {_animationSpeed:0.##}×";
        // Intermediate frames only change the counter. Rebuilding all menus and
        // toolbar overflow is necessary only on crossing a command boundary.
        var back = AnimationStepIndex > 0;
        var forward = _animation is not null && AnimationStepIndex < _animation.FrameCount - 1;
        if (back == _frameCanStepBack && forward == _frameCanStepForward) return;
        _frameCanStepBack = back;
        _frameCanStepForward = forward;
        RefreshActionControls();
    }
    private async Task SaveCurrentAnimationFrameAsync()
    {
        if (!CanSave || _animation is not { } animation || _shownPath is not { } source) return;
        var playing = _playPauseShowsPause;
        Pause(); var frame=_displayedAnimationFrame;
        _pickerOpen = true;
        UpdateEditControls();
        string? target = null;
        try
        {
            target = await ImageSavePicker.PickAsync(StorageProvider, Path.ChangeExtension(source, ".png"),
                false, $"-frame-{frame + 1}", "animation.saveFrame");
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        { if (!_windowClosed) ShowStatus(L.F("save.failed", Path.GetFileName(source), ex.Message)); return; }
        finally
        {
            _pickerOpen = false;
            if (!_windowClosed) UpdateEditControls();
            if (target is null && playing && !_windowClosed && ReferenceEquals(_animation, animation)) Play();
        }
        if (target is null || !CanSave || !ReferenceEquals(_animation, animation) || _displayedAnimationFrame != frame) return;
        if (PathComparer.Equals(target,source)) { ShowStatus(L.T("animation.keepSource")); return; }
        if (ImageEncoder.ForExtension(Path.GetExtension(target)) is not { } format) { ShowStatus(L.F("save.unsupported",Path.GetFileName(target))); return; }
        using var request=CancellationTokenSource.CreateLinkedTokenSource(_preferencesLifetime.Token); _saveRequest=request; using var lease=LeaseSource(source);
        try
        {
            RefreshActionControls();
            ShowStatus(L.F("save.saving",Path.GetFileName(target)));
            await ImageEncoder.SaveAnimationFrameAsync(source,frame,target,format,PreferredQuality(format),PreferredEncoding,request.Token);
            if (!_windowClosed && !request.IsCancellationRequested) { InvalidateThumbnail(target); ShowStatus(L.F("save.saved",Path.GetFileName(target),format.Name),autoDismiss:true); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!_windowClosed) ShowStatus(L.F("save.failed",Path.GetFileName(target),ex.Message)); }
        finally { if (_saveRequest==request) _saveRequest=null; if (!_windowClosed) RefreshActionControls(); }
    }
}
