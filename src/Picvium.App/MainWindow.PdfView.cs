using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private readonly Picvium.Imaging.Vector.PdfDocumentCache _pdfDocument = new();
    // Display reference matching the supplied Acrobat comparison (110 pixels/inch before OS scaling).
    // Export and thumbnails continue to use their separate 96-DPI policy.
    private const double PdfDisplayDpi = 110;
    private CancellationTokenSource? _pdfDetailRequest;
    private PdfDetailView? _pdfDetailView;
    private sealed record PdfDetailView(string Path, int Page, PdfRenderRegion Region, double Scale, double Left, double Top, bool IsPdf);

    // A PDF's 100% follows its point dimensions, independent of the preview and monitor scaling.
    // Edited images retain the existing raster editing/export semantics.
    private bool IsPdfPageView => _quickSession is null && _fileInformation?.PdfPageSize is not null;
    private bool IsSvgView => _quickSession is null && _fileInformation?.Format is ImageFileFormat.Svg or ImageFileFormat.Svgz;

    private void InitializePdfView() => Closed += (_, _) => { ClearPdfDetail(); _pdfDocument.Dispose(); };

    private void ClearPdfDetail()
    {
        _pdfDetailRequest?.Cancel();
        _pdfDetailRequest = null;
        _pdfDetailView = null;
        PdfDetail.IsVisible = false;
        var old = PdfDetail.Source as Bitmap;
        PdfDetail.Source = null;
        old?.Dispose();
    }

    private void UpdatePdfDetail()
    {
        if (!HasImage || !(IsPdfPageView || IsSvgView) || _shownPath is null || _windowClosed || _viewerSuspended || _openRequest is not null || Viewport.IsEmpty)
        {
            ClearPdfDetail();
            return;
        }
        var display = DisplayedImageSize(_zoom);
        var left = (Viewport.Width - display.Width) / 2 + _offset.X;
        var top = (Viewport.Height - display.Height) / 2 + _offset.Y;
        // Bound allocations to one visible region, even for extremely long pages or 3200% zoom.
        var scale = RenderScaling * Math.Min(1, 4094 / (Math.Max(Viewport.Width, Viewport.Height) * RenderScaling));
        var pageWidth = Math.Ceiling(display.Width * scale);
        var pageHeight = Math.Ceiling(display.Height * scale);
        if (!double.IsFinite(pageWidth) || !double.IsFinite(pageHeight)
            || pageWidth is < 1 or > int.MaxValue || pageHeight is < 1 or > int.MaxValue)
        {
            ClearPdfDetail();
            return;
        }
        var x = (int)Math.Floor(Math.Max(0, -left) * scale);
        var y = (int)Math.Floor(Math.Max(0, -top) * scale);
        var right = (int)Math.Min(pageWidth, Math.Ceiling((Viewport.Width - left) * scale));
        var bottom = (int)Math.Min(pageHeight, Math.Ceiling((Viewport.Height - top) * scale));
        if (right <= x || bottom <= y) { ClearPdfDetail(); return; }
        var region = new PdfRenderRegion((int)pageWidth, (int)pageHeight, x, y, right - x, bottom - y);
        var view = new PdfDetailView(_shownPath, _pageIndex, region, scale, left + x / scale, top + y / scale,IsPdfPageView);
        if (_pdfDetailView == view) return;
        ClearPdfDetail();
        _pdfDetailView = view;
        var request = new CancellationTokenSource();
        _pdfDetailRequest = request;
        _ = RenderPdfDetailAsync(view, request);
    }

    private async Task RenderPdfDetailAsync(PdfDetailView view, CancellationTokenSource request)
    {
        var token = request.Token;
        var profile = _monitorProfile;
        try
        {
            // Coalesce wheel/drag/resize events; stale work is cancelled at PDFium's progressive checkpoints.
            await Task.Delay(60, token);
            var bitmap = await Task.Run(async () =>
            {
                await ViewerDecodeSlot.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    using var decoded = view.IsPdf
                        ? _pdfDocument.Decode(view.Path, view.Page, null, view.Region, token)
                        : ImageDecoder.DecodeSvgRegion(view.Path,view.Region,token);
                    decoded.ApplyDisplayProfile(profile, token);
                    var result = new WriteableBitmap(new PixelSize(decoded.Size.Width, decoded.Size.Height), new Vector(96, 96),
                        PixelFormat.Bgra8888, AlphaFormat.Unpremul);
                    try
                    {
                        using var buffer = result.Lock();
                        decoded.CopyBgraTo(buffer.Address, buffer.RowBytes, token);
                        return result;
                    }
                    catch { result.Dispose(); throw; }
                }
                finally { ViewerDecodeSlot.Release(); }
            }, token);
            if (token.IsCancellationRequested || _windowClosed || _pdfDetailRequest != request)
            {
                bitmap.Dispose();
                return;
            }
            PdfDetail.Source = bitmap;
            PdfDetail.Width = view.Region.Width / view.Scale;
            PdfDetail.Height = view.Region.Height / view.Scale;
            Canvas.SetLeft(PdfDetail, view.Left);
            Canvas.SetTop(PdfDetail, view.Top);
            PdfDetail.IsVisible = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // The page preview remains usable; a later view change can retry a failed refinement.
            System.Diagnostics.Trace.TraceError($"Rendering PDF detail failed: {ex}");
            if (_pdfDetailRequest == request) _pdfDetailView = null;
        }
        finally
        {
            if (_pdfDetailRequest == request) _pdfDetailRequest = null;
            request.Dispose();
        }
    }
}
