using Picvium.Core.Imaging;

namespace Picvium.Imaging.Vector;

/// <summary>One viewer's bounded PDF snapshot and document. Rendering and closing always run on workers.</summary>
public sealed class PdfDocumentCache : IDisposable
{
    private PdfDecoder.Document? _document;
    private (string Path, long Length, long Modified) _stamp;
    private long _revision, _openedRevision;
    private int _disposed;
    public long OpenCount { get; private set; }

    public DecodedImage Decode(string path, int page, int? renderSize, PdfRenderRegion? region, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); ImagingEngine.EnsureInitialized(); region?.Validate();
        if (renderSize is <= 0) throw new ArgumentOutOfRangeException(nameof(renderSize));
        PdfDecoder.Gate.Wait(token);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var file = new FileInfo(path); var stamp = (file.FullName, file.Length, file.LastWriteTimeUtc.Ticks);
            var revision = Interlocked.Read(ref _revision);
            if (_document is null || _stamp != stamp || _openedRevision != revision)
            {
                _document?.Dispose(); _document = null;
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var document = new PdfDecoder.Document(input, token);
                try
                {
                    token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                    _document = document; _stamp = stamp; _openedRevision = revision; OpenCount++;
                }
                catch { document.Dispose(); throw; }
            }
            return _document.Decode(ImageDecodeLimits.Default, page, null, token, renderSize, region);
        }
        finally { PdfDecoder.Gate.Release(); }
    }
    /// <summary>Force a new snapshot even for external edits that preserve size and timestamp. No UI-thread IO.</summary>
    public void Invalidate() => Interlocked.Increment(ref _revision);
    public Task ClearAsync()
    {
        var revision = Interlocked.Increment(ref _revision);
        return Task.Run(() =>
        {
            PdfDecoder.Gate.Wait();
            try
            {
                if (Volatile.Read(ref _disposed) != 0 || Interlocked.Read(ref _revision) == revision && _openedRevision < revision)
                { _document?.Dispose(); _document = null; }
            }
            finally { PdfDecoder.Gate.Release(); }
        });
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _ = ClearAsync();
    }
}
