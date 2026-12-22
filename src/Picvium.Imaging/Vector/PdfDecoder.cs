using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImageMagick;
using Picvium.Imaging.Platform;

namespace Picvium.Imaging.Vector;

/// <summary>Static page rendering only: no action, form, JavaScript, attachment or external-resource callbacks.</summary>
internal static unsafe class PdfDecoder
{
    internal const long MaxFileBytes = 256L << 20;
    internal const int MaxPages = 10_000;
    internal static readonly SemaphoreSlim Gate = new(1);

    internal static DecodedImage Decode(Stream stream, ImageDecodeLimits limits, int? page, int? sizeHint, CancellationToken token,
        int? renderSize = null, PdfRenderRegion? region = null)
    {
        Gate.Wait(token);
        try
        {
            using var document = new Document(stream, token);
            return document.Decode(limits, page, sizeHint, token, renderSize, region);
        }
        finally { Gate.Release(); }
    }

    // All construction, use and disposal is protected by Gate (PDFium is not thread safe).
    internal sealed class Document : IDisposable
    {
        private byte[]? _bytes;
        private nint _handle;
        internal Document(Stream stream, CancellationToken token)
        {
            if (!PdfNative.IsAvailable) throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat, "PDF rendering is unavailable.");
            if (stream.Length > MaxFileBytes) throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The PDF exceeds its file-size limit.");
            _bytes = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length), pinned: true);
            stream.Position = 0;
            for (var offset = 0; offset < _bytes.Length;)
            {
                token.ThrowIfCancellationRequested(); var count = Math.Min(81920, _bytes.Length - offset);
                stream.ReadExactly(_bytes.AsSpan(offset, count)); offset += count;
            }
            fixed (byte* data = _bytes) _handle = PdfNative.Open(data, (nuint)_bytes.Length);
            if (_handle == 0)
            {
                _bytes = null;
                throw new ImageDecodeException(PdfNative.Error() == 4 ? ImageDecodeFailure.UnsupportedFormat : ImageDecodeFailure.Corrupt,
                    "The PDF could not be opened (password-protected PDFs are not supported).");
            }
        }
        internal DecodedImage Decode(ImageDecodeLimits limits, int? page, int? sizeHint, CancellationToken token, int? renderSize, PdfRenderRegion? region)
        {
            token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_handle == 0, this);
            var count = PdfNative.Count(_handle);
            if (count > MaxPages) throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The PDF has too many pages.");
            if (count <= 0) throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The PDF has no pages.");
            var index = page ?? 0;
            if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(page));
            var nativePage = PdfNative.Page(_handle, index);
            if (nativePage == 0) throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The PDF page could not be read.");
            try { return Render(nativePage, index, count, limits, sizeHint, token, renderSize, region); }
            finally { PdfNative.ClosePage(nativePage); GC.KeepAlive(_bytes); }
        }
        public void Dispose()
        {
            if (_handle != 0) { PdfNative.Close(_handle); _handle = 0; }
            _bytes = null;
        }
    }

    private static DecodedImage Render(nint page, int index, int count, ImageDecodeLimits limits, int? sizeHint, CancellationToken token,
        int? renderSize, PdfRenderRegion? region)
    {
        token.ThrowIfCancellationRequested();
        double width = PdfNative.Width(page), height = PdfNative.Height(page);
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "The PDF page dimensions are invalid.");
        var cap = Math.Min(SvgSource.MaxRasterDimension, renderSize ?? sizeHint ?? SvgSource.MaxRasterDimension);
        // The viewer supplies a device-pixel target for full-screen clarity. Export and thumbnails keep
        // their established 96-DPI sizing unless a display target is explicitly requested.
        var scale = renderSize.HasValue ? cap / Math.Max(width, height) : Math.Min(96d / 72, cap / Math.Max(width, height));
        region?.Validate();
        var w = region?.Width ?? Math.Max(1, (int)Math.Ceiling(width * scale));
        var h = region?.Height ?? Math.Max(1, (int)Math.Ceiling(height * scale));
        ImageDecoder.CheckLimits(new(w, h), limits);
        var pixels = GC.AllocateUninitializedArray<byte>(checked(w * h * 4), pinned: true);
        pixels.AsSpan().Fill(255); // PDF pages are white, including unpainted areas.
        fixed (byte* buffer = pixels)
        {
            var bitmap = PdfNative.Bitmap(w, h, buffer);
            if (bitmap == 0) throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "The PDF bitmap allocation failed.");
            try
            {
                var pause = new PdfNative.Pause { Version = 1, Callback = &PauseNow };
                var watch = Stopwatch.StartNew();
                try
                {
                    var status = PdfNative.Start(bitmap, page, region?.PageWidth ?? w, region?.PageHeight ?? h,
                        &pause, -(region?.X ?? 0), -(region?.Y ?? 0));
                    while (status == 1)
                    {
                        token.ThrowIfCancellationRequested();
                        if (watch.Elapsed > TimeSpan.FromSeconds(60))
                            throw new ImageDecodeException(ImageDecodeFailure.TooLarge, "PDF rendering exceeded its time limit.");
                        status = PdfNative.Continue(page, &pause);
                    }
                    token.ThrowIfCancellationRequested();
                    if (status != 2) throw new ImageDecodeException(ImageDecodeFailure.Corrupt, "PDF rendering failed.");
                }
                finally { PdfNative.CloseRender(page); }
            }
            finally { PdfNative.CloseBitmap(bitmap); }
        }
        var image = new MagickImage();
        try
        {
            image.ReadPixels(pixels, new PixelReadSettings((uint)w, (uint)h, StorageType.Char, PixelMapping.BGRA));
            image.ColorSpace = ColorSpace.sRGB;
            token.ThrowIfCancellationRequested();
            return new DecodedImage(image, ImageFileFormat.Pdf, index, count, new ImageSourceInfo(0, null, null))
            {
                PdfPageSize = new(width, height),
            };
        }
        catch { image.Dispose(); throw; }
    }

    // Yield whenever PDFium reaches a progressive checkpoint. Never throw across the unmanaged boundary.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int PauseNow(PdfNative.Pause* _) => 1;
}
