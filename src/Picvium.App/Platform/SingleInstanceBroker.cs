using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Picvium.App.Platform;

/// <summary>Per-user/executable-directory activation, bounded local IPC; no UI or shell commands.</summary>
internal sealed class SingleInstanceBroker : IDisposable
{
    internal const int MaximumMessageBytes = 64 * 1024;
    private readonly string _name;
    private readonly Lease _lease;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<string?> _requests = Channel.CreateBounded<string?>(new BoundedChannelOptions(16)
    { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task? _listener;
    private NamedPipeServerStream? _server;
    private bool _disposed;
    internal bool IsPrimary => _lease.Owns;
    private sealed record Request(int Version, string? Path);

    internal SingleInstanceBroker(string executableDirectory)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(executableDirectory));
        if (OperatingSystem.IsWindows()) folder = folder.ToUpperInvariant();
        var identity = folder + "\n" + Environment.UserName + "\n" + Environment.UserDomainName;
        if (OperatingSystem.IsWindows())
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            identity += "\n" + process.SessionId; // keep RDP/other desktop sessions separate
        }
        _name = "picvium-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32].ToLowerInvariant();
        try { _lease = new Lease(_name); } catch { _lifetime.Dispose(); throw; }
        if (IsPrimary) _listener = Task.Run(ListenAsync);
    }

    internal IAsyncEnumerable<string?> ReadRequestsAsync() => _requests.Reader.ReadAllAsync(_lifetime.Token);

    internal async Task<bool> ForwardAsync(string? path, CancellationToken cancellationToken = default)
    {
        if (IsPrimary) throw new InvalidOperationException("Only a secondary instance forwards requests.");
        if (path is not null) path = Path.GetFullPath(path);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Request(1, path));
        if (bytes.Length > MaximumMessageBytes || path?.Contains('\0') == true) throw new ArgumentException("Invalid external image path.", nameof(path));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
            var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
            await client.WriteAsync(header, deadline.Token).ConfigureAwait(false);
            await client.WriteAsync(bytes, deadline.Token).ConfigureAwait(false);
            await client.FlushAsync(deadline.Token).ConfigureAwait(false);
            var reply = new byte[1]; await client.ReadExactlyAsync(reply, deadline.Token).ConfigureAwait(false);
            return reply[0] == 1; // accepted into the primary queue, not a claim that decoding already finished
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        { return false; }
    }

    private async Task ListenAsync()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                _server = pipe;
                try
                {
                    await pipe.WaitForConnectionAsync(_lifetime.Token).ConfigureAwait(false);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(2));
                    var header = new byte[4]; await pipe.ReadExactlyAsync(header, deadline.Token).ConfigureAwait(false);
                    var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                    if (length is <= 0 or > MaximumMessageBytes) continue;
                    var bytes = new byte[length]; await pipe.ReadExactlyAsync(bytes, deadline.Token).ConfigureAwait(false);
                    var request = JsonSerializer.Deserialize<Request>(bytes, new JsonSerializerOptions { MaxDepth = 4 });
                    var accepted = request is { Version: 1 } && (request.Path is null
                        || Path.IsPathFullyQualified(request.Path) && !request.Path.Contains('\0')) && _requests.Writer.TryWrite(request.Path);
                    await pipe.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, deadline.Token).ConfigureAwait(false);
                    await pipe.FlushAsync(deadline.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or JsonException or ArgumentException or ObjectDisposedException)
                { /* bad/disconnected/timed-out clients never stop the primary listener */ }
                finally { _server = null; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
        { System.Diagnostics.Trace.TraceWarning($"Instance listener ended: {ex.GetType().Name}"); }
        finally { _requests.Writer.TryComplete(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _lifetime.Cancel(); _server?.Dispose();
        _listener?.GetAwaiter().GetResult();
        _lease.Dispose(); _lifetime.Dispose();
    }

    // Mutex ownership belongs to a dedicated thread, so async callers can safely dispose the lease elsewhere.
    private sealed class Lease : IDisposable
    {
        private readonly ManualResetEventSlim _stop = new();
        private readonly Thread _thread;
        internal bool Owns { get; }
        internal Lease(string name)
        {
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _thread = new Thread(() =>
            {
                try
                {
                    using var mutex = new Mutex(false, name);
                    bool owns;
                    try { owns = mutex.WaitOne(0); } catch (AbandonedMutexException) { owns = true; }
                    ready.SetResult(owns);
                    if (owns) { try { _stop.Wait(); } finally { mutex.ReleaseMutex(); } }
                }
                catch (Exception ex) { ready.TrySetException(ex); }
            }) { IsBackground = true, Name = "Picvium instance lease" };
            _thread.Start();
            try { Owns = ready.Task.GetAwaiter().GetResult(); }
            catch { _thread.Join(); _stop.Dispose(); throw; }
        }
        public void Dispose() { _stop.Set(); _thread.Join(); _stop.Dispose(); }
    }
}
