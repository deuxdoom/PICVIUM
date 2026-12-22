using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Picvium.Core.Viewing;
using Picvium.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

// Animation playback (T1-FMT-B2a, D-030): the still first frame shows at once; when all frames are decoded in the
// background, playback starts with the file's delays and play count. view.playPause pauses and resumes.
public partial class MainWindow
{
    private readonly DispatcherTimer _frameTimer = new();
    private readonly Stopwatch _playClock = new();
    private IAnimationSource? _animation;
    private bool _animationDetectionFailed;
    private CancellationTokenSource? _frameRequest;
    private int _displayedAnimationFrame;
    private double _animationSpeed = 1;
    private TimeSpan FrameDelayAtSpeed => TimeSpan.FromTicks(Math.Max(1, (long)((_playback?.CurrentDelay.Ticks ?? 1) / _animationSpeed)));
    private AnimationPlayback? _playback;
    private TimeSpan _nextFrameAt;

    private void InitializeAnimation()
    {
        _frameTimer.Tick += OnFrameTimer;
        Closed += (_, _) => StopAnimation();
    }

    private async Task LoadAnimationAsync(string path, string name, CancellationToken token)
    {
        // If probing is cancelled or fails, the still image does not prove that
        // this source is safe to replace with one frame.
        _animationDetectionFailed = true;
        IAnimationSource? animation; byte[]? firstFrame;
        try
        {
            var profile = _monitorProfile;
            (animation, firstFrame) = await Task.Run(() =>
            {
                var decoded = AnimationDecoder.Open(path, token);
                try { decoded?.ApplyDisplayProfile(profile, token); return (decoded, decoded?.IsStreaming == true ? decoded.ReadFrame(0, token) : null); }
                catch { decoded?.Dispose(); throw; }
            }, token);
        }
        catch (ImageDecodeException ex) when (!token.IsCancellationRequested)
        {
            ShowStatus(ex.Failure == ImageDecodeFailure.TooLarge
                ? L.F("animation.tooLarge", name)
                : L.F("animation.unreadable", name));
            return;
        }
        if (token.IsCancellationRequested)
        {
            animation?.Dispose();
            return;
        }
        if (animation is null)
        {
            _animationDetectionFailed = false;
            return;
        }
        StartAnimation(animation, name, firstFrame);
    }

    private void StartAnimation(IAnimationSource animation, string name, byte[]? firstFrame = null)
    {
        StopAnimation();
        _animationDetectionFailed = animation.IsTruncated;
        var bitmap = new WriteableBitmap(new PixelSize(animation.Size.Width, animation.Size.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        _animation = animation;
        _playback = new AnimationPlayback(animation.Delays, animation.PlayCount);
        if (firstFrame is null) DrawFrame(bitmap, 0); else CopyAnimationPixels(bitmap, firstFrame);
        _displayedAnimationFrame = 0;
        ReplaceBitmap(bitmap);
        _imageSize = animation.Size;
        UpdateFit();
        PlayPauseButton.IsVisible = true;
        UpdateAnimationPosition();
        UpdateImageInformation();
        if (animation.IsTruncated)
            ShowStatus(L.F("animation.partial", name, animation.FrameCount));
        Play();
    }

    private void TogglePlayback()
    {
        if (_playback is null)
            return;
        if (_playPauseShowsPause)
            Pause();
        else
            Play();
    }

    private void Play()
    {
        if (_playback is null)
            return;
        if (_playback.IsFinished)
        {
            _playback.Restart();
            _ = ShowCurrentFrameAsync();
        }
        _playClock.Restart();
        _nextFrameAt = FrameDelayAtSpeed;
        ScheduleNextFrame();
        UpdatePlayPauseButton(playing: true);
    }

    private void Pause()
    {
        _frameTimer.Stop();
        // A streaming seek can still be decoding. Keep the frame the user saw
        // when they paused, opened the editor or chose to export that frame.
        if (_frameRequest is not null)
        {
            _frameRequest.Cancel();
            if (_playback is { } playback && playback.FrameIndex != _displayedAnimationFrame)
                playback.Seek(_displayedAnimationFrame);
        }
        UpdatePlayPauseButton(playing: false);
    }

    private async void OnFrameTimer(object? sender, EventArgs e)
    {
        _frameTimer.Stop();
        if (_playback is null || !_playPauseShowsPause)
            return;
        if (!_playback.Advance())
        {
            // The last play ended; the last frame stays and play starts over.
            UpdatePlayPauseButton(playing: false);
            return;
        }
        var playback = _playback;
        if (!await ShowCurrentFrameAsync() || !ReferenceEquals(playback, _playback) || !_playPauseShowsPause) return;
        // Due times add up from the start, so coarse timer ticks (about 15 ms on Windows) do not slow playback down.
        // After a long stall (window drag, sleep) playback resumes from now instead of racing to catch up.
        _nextFrameAt += FrameDelayAtSpeed;
        if (_playClock.Elapsed - _nextFrameAt > TimeSpan.FromSeconds(1))
            _nextFrameAt = _playClock.Elapsed + FrameDelayAtSpeed;
        ScheduleNextFrame();
    }

    private void ScheduleNextFrame()
    {
        var wait = _nextFrameAt - _playClock.Elapsed;
        _frameTimer.Interval = wait > TimeSpan.FromMilliseconds(1) ? wait : TimeSpan.FromMilliseconds(1);
        _frameTimer.Start();
    }

    private async Task<bool> ShowCurrentFrameAsync()
    {
        if (_playback is null || _animation is not { } animation || Viewer.Source is not WriteableBitmap bitmap) return false;
        var index = _playback.FrameIndex;
        if (!animation.IsStreaming) { DrawFrame(bitmap, index); _displayedAnimationFrame = index; UpdateAnimationPosition(); Viewer.InvalidateVisual(); return true; }
        _frameRequest?.Cancel(); var request = _frameRequest = CancellationTokenSource.CreateLinkedTokenSource(_preferencesLifetime.Token); var token = request.Token;
        try
        {
            var pixels = await Task.Run(() => animation.ReadFrame(index, token), token);
            if (token.IsCancellationRequested || _windowClosed || !ReferenceEquals(animation, _animation) || !ReferenceEquals(bitmap, Viewer.Source) || _playback?.FrameIndex != index) return false;
            CopyAnimationPixels(bitmap, pixels); _displayedAnimationFrame = index; UpdateAnimationPosition(); Viewer.InvalidateVisual(); return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(animation, _animation))
            { Pause(); RefreshActionControls(); ShowStatus(L.F("animation.frameFailed", ex.Message)); }
            return false;
        }
        finally { if (ReferenceEquals(_frameRequest, request)) _frameRequest = null; request.Dispose(); }
    }
    private static void CopyAnimationPixels(WriteableBitmap bitmap, byte[] pixels)
    {
        using var buffer = bitmap.Lock(); var rowBytes = bitmap.PixelSize.Width * 4;
        for (var row = 0; row < bitmap.PixelSize.Height; row++) System.Runtime.InteropServices.Marshal.Copy(pixels, row * rowBytes, buffer.Address + (nint)row * buffer.RowBytes, rowBytes);
    }

    private void DrawFrame(WriteableBitmap bitmap, int index)
    {
        using var buffer = bitmap.Lock();
        _animation!.CopyFrameTo(index, buffer.Address, buffer.RowBytes);
    }

    /// <summary>Stops playback and frees the frames; the frame on screen stays until the bitmap is replaced.</summary>
    private void StopAnimation()
    {
        _frameTimer.Stop();
        _animationDetectionFailed = false;
        _playback = null;
        _frameRequest?.Cancel();
        var animation = _animation; _animation = null;
        if (animation?.IsStreaming == true) _ = Task.Run(animation.Dispose); else animation?.Dispose();
        AnimationFramePosition.IsVisible = false;
        _playPauseShowsPause = false;
        PlayPauseButton.IsVisible = false;
        PlayPauseMenu.IsVisible = false;
    }

    private bool _playPauseShowsPause;

    private void UpdatePlayPauseButton(bool playing)
    {
        _playPauseShowsPause = playing;
        // A theme supplies both states (T-ICON-01); the built-in icon changes its geometry instead.
        if (_toolbarIcons.TryGetValue(PlayPauseButton, out var icon) && icon is Image image
            && _themeBitmaps.TryGetValue(playing ? PauseIconKey : "view.playPause", out var bitmap))
            image.Source = bitmap;
        Loc.SetName(PlayPauseButton, playing ? "animation.pause" : "animation.play");
        var geometry = (Geometry?)Application.Current!.FindResource(playing ? "PauseGeometry" : "PlayGeometry");
        PlayPauseFill.Data = geometry;
        PlayPauseOutline.Data = geometry;
        Loc.SetKey(PlayPauseMenu, playing ? "menu.view.pause" : "menu.view.play");
    }

}
