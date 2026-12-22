using System.Security.Cryptography;
using Picvium.App.Localization;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private bool CanEditMetadata(FileInformation? info) =>
        CanManageFile && info is { Source.HdrHandling: SourceHdrHandling.None } && MetadataEditor.Supports(info.Format);

    private async Task EditMetadataAsync()
    {
        if (_shownPath is not { } path || _fileInformation is not { } info || !CanEditMetadata(info)) return;
        _fileOperation = true; var token = _preferencesLifetime.Token;
        try
        {
            var hash = await Task.Run(async () => { using var stream = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(stream, token)); }, token);
            var dialog = new MetadataEditWindow(info.Source.Metadata?.Descriptive); EditorAppearance.Inherit(dialog, this);
            var changes = await dialog.ShowDialog<MetadataChanges?>(this);
            if (changes is null || _windowClosed || !PathComparer.Equals(path, _shownPath)) return;
            if (await ChoiceDialog.ShowAsync(this, L.T("meta.edit"), L.F("meta.writeConfirm", Path.GetFileName(path)), [L.T("common.apply"), L.T("common.cancel")], 1, 1) != 0) return;
            StopViewerPrefetch();
            await Task.Run(() => MetadataEditor.Apply(path, hash, changes.Rating, changes.Keywords, token), token);
            if (_windowClosed) return;
            if (!PathComparer.Equals(path, _shownPath)) return;
            var position = CaptureViewerPosition();
            InvalidateThumbnail(path); await LoadAsync(path, _pageIndex, navigating: true);
            if (!PathComparer.Equals(path, _shownPath)) return;
            RestoreViewerPosition(position);
            ShowStatus(L.T("meta.saved"), autoDismiss: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!_windowClosed) ShowStatus(L.F("save.failed", Path.GetFileName(path), ex.Message)); }
        finally { _fileOperation = false; if (!_windowClosed) { UpdateMetadata(); RefreshActionControls(); } }
    }
}
