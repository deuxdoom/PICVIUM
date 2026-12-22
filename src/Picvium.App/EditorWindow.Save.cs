using Picvium.App.Localization;
using Picvium.Imaging;

namespace Picvium.App;

internal partial class EditorWindow
{
    /// <summary>The edit can be written back over the opened file: not a clipboard image, a page of a multi-page
    /// document or one animation frame, and its extension has an encoder. Other sources use Save As.</summary>
    private bool CanSaveOriginal => _originalSave && _session?.CanWriteOriginal == true;
    private bool _pickingSave;

    /// <summary>"Save" (user request 2026-11-05): writes over the original in its own format after the overwrite
    /// confirmation. <paramref name="confirmed"/> is set only when the unsaved-edit question named the overwrite.</summary>
    private async Task<bool> SaveEditorOriginalAsync(bool confirmed = false)
    {
        if (_saving || _pickingSave || _closed || !CanSaveOriginal) return false;
        if (_busy) await _rendering;
        return Ready && await SaveEditorToAsync(_source, confirmed);
    }

    private async Task<bool> SaveEditorAsAsync()
    {
        if (_saving || _pickingSave || _closed) return false;
        if (_busy) await _rendering;
        if (!Ready || _pickingSave) return false;
        var suggested = SavedPath ?? _source;
        string? target;
        _pickingSave = true;
        try
        {
            var suffix = SavedPath is not null ? "" : _frameIndex is { } frame ? $"-frame-{frame + 1}"
                : _page is { } page ? $"-page-{page + 1}"
                : _session?.OriginalInfo is { HdrHandling: not SourceHdrHandling.None } ? "-SDR" : "";
            target = await ImageSavePicker.PickAsync(StorageProvider, suggested, !_originalSave && SavedPath is null, suffix);
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            if (!_closed) EditorStatus.Text = L.F("save.failed", Path.GetFileName(suggested), ex.Message);
            return false;
        }
        finally { _pickingSave = false; }
        return target is not null && _session is { } session && await SaveEditorToAsync(target, session.IsOriginalPath(target));
    }

    internal async Task<bool> SaveEditorToAsync(string target, bool sourceOverwriteConfirmed = false)
    {
        if (!Ready || _saving || _pickingSave || _session is null) return false;
        target = Path.GetFullPath(target);
        var format = ImageEncoder.ForExtension(Path.GetExtension(target));
        if (format is null) { EditorStatus.Text = L.F("save.unsupported", Path.GetFileName(target)); return false; }
        if (_session.IsOriginalPath(target))
        {
            if (!CanSaveOriginal) { EditorStatus.Text = L.T("save.keepSource"); return false; }
            // Hold the same busy/cancel state as encoding while checking an original on a slow disk.
            using var check = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _saveRequest = check; _saving = _busy = true; UpdateEditorState();
            bool unchanged;
            try
            {
                unchanged = await _session.IsOriginalUnchangedAsync(check.Token);
                if (_closed || check.IsCancellationRequested) return false;
            }
            catch (OperationCanceledException) when (check.IsCancellationRequested) { return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!_closed) EditorStatus.Text = L.F("save.failed", Path.GetFileName(target), ex.Message);
                return false;
            }
            finally { _saveRequest = null; _saving = _busy = false; if (!_closed) UpdateEditorState(); }
            if (!unchanged)
            {
                var choice = await ChoiceDialog.ShowAsync(this, L.T("save.overwriteTitle"), L.T("editor.sourceChanged"),
                    [L.T("save.title"), L.T("common.cancel")], 1, 1);
                return choice == 0 && await SaveEditorAsAsync();
            }
            if (!sourceOverwriteConfirmed
                && await ChoiceDialog.ShowAsync(this, L.T("save.overwriteTitle"), L.F("save.overwriteMessage", Path.GetFileName(target)),
                    [L.T("save.overwrite"), L.T("common.cancel")], 1, 1) != 0) return false;
        }
        if (HasDraft) { await CommitEditorDraftAsync(); if (HasDraft) return false; }
        if (HasPendingCrop) { await CommitEditorCropAsync(); if (HasPendingCrop) return false; }
        if (!Ready) return false;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _saveRequest = request; _saving = _busy = true; UpdateEditorState();
        try
        {
            EditorStatus.Text = L.F("save.saving", Path.GetFileName(target));
            await _session.SaveAsync(_edits.Edits, target, format, _quality(format), request.Token, _saveOptions);
            SavedPath = target; _savedPosition = CaptureEditorPosition(); _savedSteps = _edits.Edits.ToArray();
            EditorStatus.Text = L.F("save.saved", Path.GetFileName(target), format.Name);
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        { if (!_closed) EditorStatus.Text = L.T("batch.cancelled"); return false; }
        catch (EditorSourceChangedException) { EditorStatus.Text = L.T("editor.sourceChanged"); return false; }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Editor save: {ex}");
            if (!_closed) EditorStatus.Text = L.F("save.failed", Path.GetFileName(target), ex.Message);
            return false;
        }
        finally { _saveRequest = null; _saving = _busy = false; if (!_closed) UpdateEditorState(); }
    }
}
