using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private CancellationTokenSource? _rawFullRequest;

    private static bool IsRawPath(string path) => ExtensionCandidates.TryGetValue(Path.GetExtension(path), out var format)
        && format.Format is ImageFileFormat.CameraRaw or ImageFileFormat.SigmaX3f or ImageFileFormat.GoProGpr
        && format.IsAvailable;

    private async Task ReplaceRawPreviewAsync(string path, int? page, int pdfSize, CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _preferencesLifetime.Token);
        _rawFullRequest?.Cancel(); _rawFullRequest = request; token = request.Token;
        var profile = _monitorProfile;
        try
        {
            var full = await Task.Run(async () =>
            {
                await ViewerDecodeSlot.WaitAsync(token).ConfigureAwait(false);
                try { return DecodeToBitmap(path, token, page, pdfSize, profile); }
                finally { ViewerDecodeSlot.Release(); }
            }, token);
            if (token.IsCancellationRequested || _windowClosed || _quickSession is not null || _quickBusy) { full.Bitmap.Dispose(); return; }
            var previousSize = _imageSize;
            ReplaceBitmap(full.Bitmap); _imageSize = full.Size; _fileInformation = full.Information;
            if (!_fitMode && full.Size.Width > 0) _zoom *= (double)previousSize.Width / full.Size.Width;
            UpdateView(); UpdatePageControls();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or ImageDecodeException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"RAW full development: {ex.GetType().Name}");
            if (!_windowClosed && !token.IsCancellationRequested) ShowStatus(Localization.L.T("info.rawFullFailed"));
        }
        finally { if (_rawFullRequest == request) _rawFullRequest = null; }
    }
}
