using Picvium.App.Localization;
using Picvium.Imaging;
using Picvium.Imaging.Platform;
using Picvium.Imaging.Upscale;

namespace Picvium.App;

// ai.upscale (T5A-03, D-077): decode the shown source page at full precision and save the result as a new file.
// Editing and its history live in EditorWindow. Windows x64 only (D-075).
public partial class MainWindow
{
    // One GPU check per session, in a child process (D-075): started on first use, shared by later dialogs.
    private Task<VulkanStatus>? _vulkanCheck;

    private async Task AiUpscaleAsync()
    {
        if (!CanEdit || !await ConfirmQuickTransitionAsync() || !CanEdit || _shownPath is not { } source) return;
        StopSlideshow();
        using var sourceLease = LeaseSource(source);
        _vulkanCheck ??= VulkanProbe.DetectAsync(_preferencesLifetime.Token);
        var page = _pageCount > 1 ? _pageIndex : (int?)null;
        var saved = await AiUpscaleWindow.ShowAsync(this, source, _imageSize, AiUpscaler.Support, _vulkanCheck,
            (model, scale, progress, token) => AiUpscaler.UpscaleAsync(source, page, [], model, scale, progress, token), PreferredQuality, PreferredEncoding,
            protectedOriginal: IsClipboardSource || page is not null || _animationDetectionFailed
                || _fileInformation is not { } info || info.Source.HdrHandling != SourceHdrHandling.None || !ImageEncoder.CanWriteOriginal(source, info.Format)
                ? source : null);
        if (saved is null || _windowClosed) return;
        InvalidateThumbnail(saved);
        _folderRequest?.Cancel();
        _folder = null;
        await LoadAsync(saved, null, navigating: true);
        if (!_windowClosed && PathComparer.Equals(_shownPath, saved))
            ShowStatus(L.F("upscale.saved", Path.GetFileName(saved)), autoDismiss: true);
    }
}
