using Avalonia.Media.Imaging;
using Picvium.App.Localization;
using Picvium.Imaging;
using Picvium.Imaging.Platform;

namespace Picvium.App;

public partial class MainWindow
{
    private bool _animationLoading;
    private bool CanEdit => !_windowClosed && !_pickerOpen && !_fileOperation && !_quickBusy && !_quickAsking && _quickSelectionOrigin is null && _openRequest is null && _saveRequest is null
        && HasImage && _animation is null && !_animationLoading && _fileInformation is not null
        && Viewer.Source is WriteableBitmap;

    private void UpdateEditControls()
    {
        UpdateQuickControls();
        UpdateToolControls();
        RefreshActionControls();
    }

    private bool _editorOpening;
    private TaskCompletionSource? _editorFinished;
    private bool CanOpenEditor => CanEdit || (!_windowClosed && !_fileOperation && !_pickerOpen && _openRequest is null && _saveRequest is null
        && HasImage && _animation is not null && !_animationLoading && _fileInformation is not null);

    private async Task OpenImageEditorAsync(EditorTool tool = EditorTool.None)
    {
        if (!CanOpenEditor || _editorOpening) return;
        if (!await ConfirmQuickTransitionAsync() || !CanOpenEditor || _editorOpening || _shownPath is not { } source) return;
        StopSlideshow();
        using var sourceLease = LeaseSource(source);
        HideStatus();
        _editorOpening = true;
        var finished = _editorFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RefreshActionControls();
        var resume = _playPauseShowsPause;
        var animation = _animation;
        try
        {
            var frame = _animation is not null ? (int?)_displayedAnimationFrame : null;
            if (frame is not null) Pause();
            var page = _pageCount > 1 ? _pageIndex : (int?)null;
            var result = await EditorWindow.ShowAsync(this, source, page, [], PreferredQuality,
                () => _vulkanCheck ??= VulkanProbe.DetectAsync(_preferencesLifetime.Token), tool, frame, PreferredEncoding,
                originalSave: !IsClipboardSource && !_animationDetectionFailed, position: CaptureViewerPosition());
            if (result is null || _windowClosed) return;
            var saved = result.SavedPath;
            InvalidateThumbnail(saved);
            _folderRequest?.Cancel(); _folder = null;
            await LoadAsync(saved, null, navigating: true);
            if (PathComparer.Equals(_shownPath, saved)) RestoreViewerPosition(result.Position);
            if (!result.DiscardedChanges && !_windowClosed && PathComparer.Equals(_shownPath, saved))
                ShowStatus(L.F("save.saved", Path.GetFileName(saved), ImageEncoder.ForExtension(Path.GetExtension(saved))?.Name ?? ""), autoDismiss: true);
        }
        finally
        {
            _editorOpening = false; _editorFinished = null; finished.TrySetResult();
            if (!_windowClosed && resume && animation is not null && _animation == animation) Play();
            if (!_windowClosed) RefreshActionControls();
            if (!_windowClosed && _monitorReloadPending) _ = RefreshMonitorProfileAsync();
        }
    }
}
