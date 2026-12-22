namespace Picvium.Imaging;

/// <summary>Temporary clipboard PNG kept alive until its last viewer/editor read completes.</summary>
public sealed class OwnedImageSource : IDisposable
{
    private readonly TemporaryWorkspace _workspace;
    private int _references = 1, _ownerReleased;
    private readonly object _sync = new();
    public string Path { get; }
    private OwnedImageSource(TemporaryWorkspace workspace) { _workspace = workspace; Path = System.IO.Path.Combine(workspace.DirectoryPath, "clipboard.png"); }
    public static OwnedImageSource Create(Action<Stream> encode, CancellationToken token)
    {
        var source = new OwnedImageSource(TemporaryWorkspace.CreateEditor());
        try
        {
            token.ThrowIfCancellationRequested();
            using (var output = new FileStream(source.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) encode(output);
            token.ThrowIfCancellationRequested();
            return source;
        }
        catch { source.Dispose(); throw; }
    }
    public IDisposable Acquire()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_ownerReleased != 0, this);
            _references++;
            return new Lease(this);
        }
    }
    public void Dispose() { lock (_sync) { if (_ownerReleased != 0) return; _ownerReleased = 1; Release(); } }
    private void Release() { lock (_sync) { if (--_references == 0) _ = Task.Run(_workspace.Dispose); } }
    private sealed class Lease(OwnedImageSource owner) : IDisposable
    {
        private OwnedImageSource? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }
}
