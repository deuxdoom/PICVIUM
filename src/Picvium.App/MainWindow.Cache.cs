using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Picvium.App.Platform;
using Picvium.Core.Imaging;
using Picvium.Core.Viewing;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private const long ViewerCacheBudget = 192L << 20;
    private const int ViewerCacheEntryLimit = 64 << 20;
    private const int PrefetchInputLimit = 32 << 20;
    private const int FirstPrefetchDelayMs = 1200;
    private const int NavigationPrefetchDelayMs = 300;
    private bool _browsingFolder;
    private static readonly object ViewerCacheSync = new();
    private static readonly LruCache<ViewerCacheKey, ViewerFrame> ViewerFrames = new(ViewerCacheBudget, comparer: new ViewerCacheKeyComparer());
    private static readonly SemaphoreSlim PrefetchSlot = new(1);
    private CancellationTokenSource? _prefetchRequest;
    private Task? _prefetchTask;
    internal Task? PrefetchCompletion => _prefetchTask;
    private int _prefetchGeneration;
    internal static long ViewerNativeDecodes, ViewerCacheHits, ViewerPrefetchDecodes;
    internal static long ViewerCachedBytes { get { lock (ViewerCacheSync) return ViewerFrames.Size; } }

    private readonly record struct ViewerCacheKey(string Path, long Length, long Modified, int Page)
    {
        internal static ViewerCacheKey Read(string path, int? page)
        {
            var file = new FileInfo(path);
            return new(System.IO.Path.GetFullPath(path), file.Length, file.LastWriteTimeUtc.Ticks, page ?? -1);
        }
    }

    private sealed class ViewerCacheKeyComparer : IEqualityComparer<ViewerCacheKey>
    {
        public bool Equals(ViewerCacheKey x, ViewerCacheKey y) => x.Length == y.Length && x.Modified == y.Modified
            && x.Page == y.Page && PathComparer.Equals(x.Path, y.Path);
        public int GetHashCode(ViewerCacheKey key) => HashCode.Combine(PathComparer.GetHashCode(key.Path), key.Length, key.Modified, key.Page);
    }

    private sealed record ViewerFrame(byte[] Pixels, ImagePixelSize Size, ImageFileFormat Format, int Page, int PageCount, FileInformation Information)
    {
        internal WriteableBitmap CreateBitmap(CancellationToken token, byte[]? profile = null)
        {
            token.ThrowIfCancellationRequested();
            var pixels = ImageColorManagement.ForDisplay(Pixels, Size.Width, Size.Height, profile, token);
            token.ThrowIfCancellationRequested();
            var bitmap = new WriteableBitmap(new PixelSize(Size.Width, Size.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            try
            {
                using var buffer = bitmap.Lock();
                var rowBytes = Size.Width * 4;
                for (var row = 0; row < Size.Height; row++)
                {
                    token.ThrowIfCancellationRequested();
                    Marshal.Copy(pixels, row * rowBytes, buffer.Address + (nint)row * buffer.RowBytes, rowBytes);
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
    }

    private static bool Cacheable(ImageFileFormat format) => !ImageFormats.Get(format).IsVector
        && format is not (ImageFileFormat.Pdf or ImageFileFormat.EpsPreview or ImageFileFormat.CameraRaw
            or ImageFileFormat.SigmaX3f or ImageFileFormat.GoProGpr or ImageFileFormat.Ani);

    private static ViewerFrame CaptureViewerFrame(DecodedImage decoded, FileInformation information, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pixels = GC.AllocateUninitializedArray<byte>(checked((int)decoded.Size.PixelCount * 4));
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { decoded.CopyBgraTo(pinned.AddrOfPinnedObject(), decoded.Size.Width * 4, token); }
        finally { pinned.Free(); }
        return new(pixels, decoded.Size, decoded.Format, decoded.Page, decoded.PageCount, information);
    }

    private static ViewerFrame? CachedViewerFrame(ViewerCacheKey key)
    {
        lock (ViewerCacheSync) return ViewerFrames.TryGet(key, out var frame) ? frame : null;
    }

    private static void StoreViewerFrame(ViewerCacheKey key, ViewerFrame frame, CancellationToken token)
    {
        if (frame.Pixels.Length > ViewerCacheEntryLimit) return;
        lock (ViewerCacheSync)
        {
            if (!token.IsCancellationRequested) ViewerFrames.Add(key, frame, frame.Pixels.Length);
        }
    }

    private static void InvalidateViewerCache(string path)
    {
        lock (ViewerCacheSync)
            foreach (var key in ViewerFrames.Keys.Where(key => PathComparer.Equals(key.Path, path))) ViewerFrames.Remove(key);
    }

    private void StopViewerPrefetch(bool clearCache = false)
    {
        lock (ViewerCacheSync)
        {
            _prefetchGeneration++;
            if (clearCache) ViewerFrames.Clear();
        }
        var request = Interlocked.Exchange(ref _prefetchRequest, null);
        try { request?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ScheduleViewerPrefetch()
    {
        if (_windowClosed || _viewerSuspended || _openRequest is not null || _folderRequest is not null
            || _quickBusy || _quickSession is not null || _editorOpening || _saveRequest is not null
            || _folder is not { } folder || _shownPath is not { } current) return;
        StopViewerPrefetch();
        var paths = new[] { folder.Target(NavigationStep.Next), folder.Target(NavigationStep.Previous) }
            .OfType<string>().Where(path => !PathComparer.Equals(path, current)).Distinct(PathComparer).ToArray();
        if (paths.Length == 0) return;
        var request = _prefetchRequest = new CancellationTokenSource();
        var token = request.Token;
        var generation = _prefetchGeneration;
        // Opening a single image is common. Leave time to view and close it without
        // reading either neighbour. Browsing by keys or the strip gets a shorter delay.
        var delay = _browsingFolder ? NavigationPrefetchDelayMs : FirstPrefetchDelayMs;
        _prefetchTask = Task.Run(async () =>
        {
            try
            {
                foreach (var path in paths)
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    delay = NavigationPrefetchDelayMs;
                    await PrefetchSlot.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var key = ViewerCacheKey.Read(path, null);
                        if (key.Length is <= 0 or > PrefetchInputLimit || CachedViewerFrame(key) is not null) continue;
                        byte[] encoded;
                        // A prefetch must not prevent the user or file manager from renaming/deleting the source.
                        await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                            65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                        {
                            var header = new byte[Math.Min((int)key.Length, ImageFormats.HeaderLength)];
                            await input.ReadExactlyAsync(header, token).ConfigureAwait(false);
                            if (ImageFormats.Detect(header, Path.GetExtension(path), key.Length) is not { } format
                                || !Cacheable(format)) continue;
                            token.ThrowIfCancellationRequested();
                            encoded = GC.AllocateUninitializedArray<byte>((int)key.Length);
                            header.CopyTo(encoded, 0);
                            await input.ReadExactlyAsync(encoded.AsMemory(header.Length), token).ConfigureAwait(false);
                        }
                        token.ThrowIfCancellationRequested();
                        if (ViewerCacheKey.Read(path, null) != key) continue;
                        using var decoded = ImageDecoder.DecodeRasterSnapshot(encoded, Path.GetExtension(path),
                            new ImageDecodeLimits(ImageDecodeLimits.Default.MaxDimension, ViewerCacheEntryLimit / 4), token);
                        if (!Cacheable(decoded.Format)) continue;
                        var file = new FileInfo(path);
                        var information = new FileInformation(decoded.Format, decoded.SourceInfo, file.Length, FileTimestamps.Read(file), path, decoded.PdfPageSize);
                        var frame = CaptureViewerFrame(decoded, information, token);
                        if (ViewerCacheKey.Read(path, null) != key) continue;
                        lock (ViewerCacheSync)
                        {
                            if (generation != _prefetchGeneration || token.IsCancellationRequested) continue;
                            ViewerFrames.Add(key, frame, frame.Pixels.Length);
                            Interlocked.Increment(ref ViewerPrefetchDecodes);
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageDecodeException or ArgumentException)
                    { /* Prefetch is optional; opening the file itself still reports the real error. */ }
                    finally { PrefetchSlot.Release(); }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Viewer prefetch: {ex.GetType().Name}"); }
            finally
            {
                Interlocked.CompareExchange(ref _prefetchRequest, null, request);
                request.Dispose();
            }
        });
    }
}
