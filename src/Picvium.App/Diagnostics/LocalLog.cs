using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace Picvium.App.Diagnostics;

/// <summary>Bounded, local-only diagnostics. Ordinary trace calls never wait for disk I/O.</summary>
internal sealed class LocalLog : TraceListener
{
    internal const int FileSizeLimit = 1024 * 1024;
    internal const int FileCount = 4;
    private readonly RollingLogFile _file;
    private readonly Channel<Entry> _queue;
    private readonly Task _worker;
    private int _dropped, _disposed;
    private sealed record Entry(byte[]? Bytes, TaskCompletionSource? Completion = null);

    internal LocalLog(string directory, int fileSizeLimit = FileSizeLimit, int fileCount = FileCount, int queueCapacity = 128)
    {
        _file = new RollingLogFile(directory, fileSizeLimit, fileCount);
        _queue = Channel.CreateBounded<Entry>(new BoundedChannelOptions(queueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait, SingleReader = true, AllowSynchronousContinuations = false,
        });
        _worker = Task.Run(WriteQueuedAsync);
    }

    internal string DirectoryPath => _file.DirectoryPath;
    public override bool IsThreadSafe => true;

    internal static LocalLog Start(string directory)
    {
        var log = new LocalLog(directory);
        Trace.Listeners.Add(log);
        log.Enqueue(TraceEventType.Information, $"PICVIUM {typeof(Program).Assembly.GetName().Version} started; {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        return log;
    }

    public override void Write(string? message) => Enqueue(TraceEventType.Information, message);
    public override void WriteLine(string? message) => Enqueue(TraceEventType.Information, message);
    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        => Enqueue(eventType, message);
    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
        => Enqueue(eventType, args is null ? format : string.Format(CultureInfo.InvariantCulture, format ?? "", args));

    private static byte[] Format(TraceEventType severity, string? message)
    {
        // Even a single enormous exception must fit in the file budget and the bounded queue.
        var text = message ?? "";
        if (text.Length > 4000) text = text[..4000] + " [truncated]";
        return Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} [{severity}] pid={Environment.ProcessId} {text}\n");
    }

    private void Enqueue(TraceEventType severity, string? message)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!_queue.Writer.TryWrite(new(Format(severity, message)))) Interlocked.Increment(ref _dropped);
    }

    private async Task WriteQueuedAsync()
    {
        await foreach (var entry in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            WriteDroppedCount();
            if (entry.Bytes is { } bytes) _file.Append(bytes);
            entry.Completion?.TrySetResult();
        }
        WriteDroppedCount();
    }

    private void WriteDroppedCount()
    {
        var dropped = Interlocked.Exchange(ref _dropped, 0);
        if (dropped > 0) _file.Append(Format(TraceEventType.Warning, $"Log queue full: {dropped} entries dropped."));
    }

    internal async Task DrainAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) { await _worker.ConfigureAwait(false); return; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try { await _queue.Writer.WriteAsync(new(null, completion)).ConfigureAwait(false); }
        catch (ChannelClosedException) { await _worker.ConfigureAwait(false); return; }
        await completion.Task.ConfigureAwait(false);
    }

    // Last-chance exception handlers cannot rely on the background worker surviving process termination.
    internal bool WriteCritical(string context, Exception exception)
    {
        try { return _file.Append(Format(TraceEventType.Critical, $"{context}: {exception}"), durable: true); }
        catch (Exception) { return false; } // Logging must not replace the original failure.
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Trace.Listeners.Remove(this);
            _queue.Writer.TryComplete();
            _worker.Wait(TimeSpan.FromSeconds(2));
        }
        base.Dispose(disposing);
    }
}

/// <summary>Serializes rotation across processes sharing the same profile, including Setup and Portable.</summary>
internal sealed class RollingLogFile
{
    internal string DirectoryPath { get; }
    private readonly int _sizeLimit, _fileCount;
    private readonly string _mutexName;

    internal RollingLogFile(string directory, int sizeLimit, int fileCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sizeLimit, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(fileCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fileCount, 10);
        DirectoryPath = Path.GetFullPath(directory);
        _sizeLimit = sizeLimit;
        _fileCount = fileCount;
        var identity = OperatingSystem.IsWindows() ? DirectoryPath.ToUpperInvariant() : DirectoryPath;
        _mutexName = "Picvium.Log." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
    }

    internal bool Append(byte[] bytes, bool durable = false) => WithLock(() =>
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, "picvium.log");
        var length = Math.Min(bytes.Length, _sizeLimit);
        if (File.Exists(path) && new FileInfo(path).Length + length > _sizeLimit)
        {
            for (var index = _fileCount - 1; index > 0; index--)
            {
                var previous = index == 1 ? path : Path.Combine(DirectoryPath, $"picvium.{index - 1}.log");
                if (File.Exists(previous)) File.Move(previous, Path.Combine(DirectoryPath, $"picvium.{index}.log"), overwrite: true);
            }
            // With one retained file there is no archive; otherwise the move already removed this path.
            if (_fileCount == 1) File.Delete(path);
        }
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(bytes, 0, length);
        if (durable) stream.Flush(flushToDisk: true);
    });

    internal bool WithLock(Action action)
    {
        try
        {
            using var mutex = new Mutex(false, _mutexName);
            var acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromMilliseconds(250)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return false;
                action();
                return true;
            }
            finally { if (acquired) mutex.ReleaseMutex(); }
        }
        catch (Exception) { return false; } // Read-only/full disks and failed locks must never break the viewer.
    }
}
