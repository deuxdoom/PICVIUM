using System.Security.Cryptography;
using Picvium.App.Localization;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private bool CanOrientJpeg => CanEdit && CanManageFile &&
        _fileInformation is { Format: ImageFileFormat.Jpeg, Source.HdrHandling: SourceHdrHandling.None };
    private async Task OrientJpegAsync(JpegOrientationOperation operation)
    {
        if (!CanOrientJpeg || _shownPath is not { } path) return;
        var token = _preferencesLifetime.Token;
        _fileOperation = true; RefreshActionControls();
        try
        {
            var hash = await Task.Run(async () =>
            {
                using var stream = File.OpenRead(path);
                return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
            }, token);
            if (_windowClosed || !PathComparer.Equals(path, _shownPath)) return;
            if (await ChoiceDialog.ShowAsync(this, L.T("jpeg.title"), L.F("jpeg.confirm", Path.GetFileName(path)),
                [L.T("jpeg.apply"), L.T("common.cancel")], 1, 1) != 0) return;
            if (_windowClosed || !PathComparer.Equals(path, _shownPath)) return;
            StopViewerPrefetch();
            await Task.Run(() => JpegOrientationEditor.Apply(path, hash, operation, token), token);
            if (_windowClosed) return;
            InvalidateThumbnail(path);
            if (!PathComparer.Equals(path, _shownPath)) return;
            await LoadAsync(path, null, navigating: true);
            if (!_windowClosed && PathComparer.Equals(path, _shownPath)) ShowStatus(L.T("jpeg.saved"), autoDismiss: true);
        }
        finally
        {
            _fileOperation = false;
            if (!_windowClosed) { UpdateMetadata(); RefreshActionControls(); }
        }
    }
}
