using Avalonia.Platform.Storage;
using Picvium.Imaging;
using Picvium.App.Localization;

namespace Picvium.App;

// file.saveAs (T4-01, D-042): FastStone "따로 저장…" / ACDSee "Save As…" (Ctrl+S). The engine re-encodes the
// source at full precision; the original is overwritten only after an explicit confirmation.
// Lossy formats use the quality from Preferences only; saving never asks for it (user instruction 2026-10-13).
// After saving, the saved file is shown (its folder is listed again).
public partial class MainWindow
{
    private CancellationTokenSource? _saveRequest;
    private bool CanSave => !_windowClosed && !_pickerOpen && !_fileOperation && !_quickBusy && !_quickAsking && _quickSelectionOrigin is null
        && _openRequest is null && _saveRequest is null
        && HasImage && _fileInformation is not null && _shownPath is not null;

    /// <summary>The viewer edit can be written back over its file: a single-page, non-clipboard source whose
    /// extension has an encoder. Multi-page documents, clipboard images and read-only formats use Save As.</summary>
    private bool OriginalWritable => _quickSession?.CanWriteOriginal == true && !IsClipboardSource
        && !_animationDetectionFailed && _pageCount <= 1;

    /// <summary>Viewer edit "Save" (user request 2026-11-05): writes over the source in its own format after the
    /// overwrite confirmation. <paramref name="confirmed"/> is set only when the unsaved-edit question named the overwrite.</summary>
    private async Task<bool> SaveOriginalAsync(bool confirmed = false)
        => OriginalWritable && _shownPath is { } source && await SaveToAsync(source, sourceOverwriteConfirmed: confirmed);

    private async Task<bool> SaveAsAsync()
    {
        if (!CanSave || _shownPath is not { } source)
            return false;
        var page = _pageIndex;
        var session = _quickSession;
        string? target;
        _pickerOpen = true;
        UpdateEditControls();
        try
        {
            var suffix = _pageCount > 1 ? $"-page-{page + 1}" : _fileInformation!.Source.HdrHandling != SourceHdrHandling.None
                ? "-SDR" : _animation is not null || _animationDetectionFailed ? "-1" : "";
            target = await ImageSavePicker.PickAsync(StorageProvider, source, IsClipboardSource, suffix);
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            if (!_windowClosed) ShowStatus(L.F("save.failed", Path.GetFileName(source), ex.Message));
            return false;
        }
        finally { _pickerOpen = false; if (!_windowClosed) UpdateEditControls(); }
        // Slideshow and watcher wait for the picker. A separately requested open can still supersede it.
        return target is not null && PathComparer.Equals(_shownPath, source) && _pageIndex == page && _quickSession == session
            && await SaveToAsync(target, sourceOverwriteConfirmed: PathComparer.Equals(target, source));
    }

    /// <summary>Encodes the shown source page to <paramref name="target"/>; the format follows the extension.</summary>
    internal async Task<bool> SaveToAsync(string target, bool sourceOverwriteConfirmed = false)
    {
        if (!CanSave || _shownPath is not { } source)
            return false;
        target = Path.GetFullPath(target);
        using var sourceLease = LeaseSource(source);
        var format = ImageEncoder.ForExtension(Path.GetExtension(target));
        var name = Path.GetFileName(target);
        if (format is null)
        {
            ShowStatus(L.F("save.unsupported", name));
            return false;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_preferencesLifetime.Token);
        _saveRequest = request;
        UpdateEditControls();
        try
        {
            var encoding = PreferredEncoding;
            var keepAnimation = _animation is not null && encoding.PreserveAnimation && ImageEncoder.CanPreserveAnimation(format);
            var original = PathComparer.Equals(target, source);
            if (original && (IsClipboardSource || _pageCount > 1 || _animationDetectionFailed || _animation is not null && !keepAnimation
                || _quickSession?.CanWriteOriginal == false || _fileInformation!.Source.HdrHandling != SourceHdrHandling.None
                || !ImageEncoder.CanWriteOriginal(source, _fileInformation.Format)))
            {
                ShowStatus(L.T("save.keepSource"));
                return false;
            }
            if (_animation is not null && !keepAnimation && await ChoiceDialog.ShowAsync(this, L.T("save.title"), L.T("save.animationFirstFrame"),
                [L.T("save.firstFrame"), L.T("common.cancel")], 0, 1) != 0) return false;
            if (!sourceOverwriteConfirmed && original && await ChoiceDialog.ShowAsync(this, L.T("save.overwriteTitle"),
                    L.F("save.overwriteMessage", name), [L.T("save.overwrite"), L.T("common.cancel")], 1, 1) != 0)
                return false;
            request.Token.ThrowIfCancellationRequested();
            ShowStatus(L.F("save.saving", name));
            if (_quickSession is { } session)
                await session.SaveAsync(_quickHistory.Edits, target, format, PreferredQuality(format), request.Token, encoding);
            else if (keepAnimation) await ImageEncoder.SaveAnimationAsync(source, target, format, PreferredQuality(format), encoding, request.Token);
            else await ImageEncoder.SaveAsync(source, _pageCount > 1 ? _pageIndex : null, [], target, format,
                PreferredQuality(format), request.Token, options: encoding);
            request.Token.ThrowIfCancellationRequested();
            InvalidateThumbnail(target);
            _folderRequest?.Cancel();
            _folder = null;
            // The successful save's own reload must not cancel this completed operation.
            _saveRequest = null;
            var position = CaptureViewerPosition();
            if (_quickSession is not null) await DropQuickSessionAsync();
            if (_windowClosed || _openRequest is not null || !PathComparer.Equals(_shownPath, source)) return true;
            await LoadAsync(target, null, navigating: true);
            if (!_windowClosed && HasImage && _openRequest is null && PathComparer.Equals(_shownPath, target))
            {
                RestoreViewerPosition(position);
                ShowStatus(L.F("save.saved", name, format.Name), autoDismiss: true);
            }
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!_windowClosed && _openRequest is null && PathComparer.Equals(_shownPath, source))
                ShowStatus(L.T("batch.cancelled"), autoDismiss: true);
            return false;
        }
        catch (EditorSourceChangedException)
        { if (!_windowClosed) ShowStatus(L.T("editor.sourceChanged")); return false; }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Saving {target} failed: {ex}");
            if (!_windowClosed && !request.IsCancellationRequested) ShowStatus(L.F("save.failed", name, ex.Message));
            return false;
        }
        finally
        {
            if (_saveRequest == request) _saveRequest = null;
            if (!_windowClosed) UpdateEditControls();
        }
    }
}

/// <summary>Both editing surfaces use the same formats, starting location and native overwrite prompt.</summary>
internal static class ImageSavePicker
{
    internal static async Task<string?> PickAsync(IStorageProvider storage, string suggested, bool temporary, string suffix,
        string titleKey = "save.title")
    {
        var preferred = ImageEncoder.ForExtension(Path.GetExtension(suggested)) ?? ImageEncoder.Formats[0];
        var choices = ImageEncoder.Formats.OrderBy(format => format == preferred ? 0 : 1)
            .Select(format => new FilePickerFileType(format.Name)
                { Patterns = format.Extensions.Select(extension => "*." + extension).ToArray() }).ToList();
        using var folder = temporary ? null : await storage.TryGetFolderFromPathAsync(Path.GetDirectoryName(suggested)!);
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T(titleKey),
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggested) + suffix + "." + preferred.Extension,
            DefaultExtension = preferred.Extension, FileTypeChoices = choices, ShowOverwritePrompt = true,
            SuggestedStartLocation = folder,
        });
        return file?.TryGetLocalPath() is { } target ? Path.GetFullPath(target) : null;
    }
}
