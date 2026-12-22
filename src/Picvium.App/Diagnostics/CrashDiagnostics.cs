using System.Diagnostics;
using System.Text;
using Avalonia.Threading;

namespace Picvium.App.Diagnostics;

/// <summary>Records managed failures without suppressing the runtime's exception/termination policy.</summary>
internal sealed class CrashDiagnostics : IDisposable
{
    private const string MarkerPrefix = "PICVIUM-CRASH-v1 ";
    private readonly LocalLog _log;
    private readonly RollingLogFile _files;
    private readonly string _markerPath;
    private Dispatcher? _dispatcher;
    private int _fatalRecorded;

    internal CrashDiagnostics(LocalLog log)
    {
        _log = log;
        _files = new RollingLogFile(log.DirectoryPath, LocalLog.FileSizeLimit, LocalLog.FileCount);
        _markerPath = Path.Combine(log.DirectoryPath, "crash.pending");
        AppDomain.CurrentDomain.UnhandledException += OnDomainException;
        TaskScheduler.UnobservedTaskException += OnTaskException;
    }

    internal string LogsDirectory => _log.DirectoryPath;

    internal void AttachDispatcher(Dispatcher dispatcher)
    {
        if (_dispatcher is not null) return;
        _dispatcher = dispatcher;
        dispatcher.UnhandledException += OnDispatcherException;
    }

    private void OnDomainException(object sender, UnhandledExceptionEventArgs args)
        => RecordFatal("AppDomain.UnhandledException", args.ExceptionObject as Exception ?? new Exception("Non-Exception runtime failure"));

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        RecordFatal("Dispatcher.UnhandledException", args.Exception);
        // Do not mark this handled: continuing an arbitrary failed UI operation can corrupt editor state.
    }

    private void OnTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
        => _log.TraceEvent(null, "PICVIUM", TraceEventType.Error, 0, $"TaskScheduler.UnobservedTaskException: {args.Exception}");

    internal void RecordFatal(string context, Exception exception)
    {
        if (Interlocked.Exchange(ref _fatalRecorded, 1) != 0) return;
        _log.WriteCritical(context, exception);
        _files.WithLock(() =>
        {
            Directory.CreateDirectory(LogsDirectory);
            using var stream = new FileStream(_markerPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            var bytes = Encoding.UTF8.GetBytes($"{MarkerPrefix}{DateTimeOffset.UtcNow:O} {Environment.ProcessId} {Guid.NewGuid():N}");
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        });
    }

    internal Task<string?> ReadPreviousCrashAsync() => Task.Run(() =>
    {
        string? notice = null;
        _files.WithLock(() =>
        {
            if (File.Exists(_markerPath) && new FileInfo(_markerPath).Length <= 256)
            {
                var text = File.ReadAllText(_markerPath);
                if (text.StartsWith(MarkerPrefix, StringComparison.Ordinal)) notice = text;
            }
        });
        return notice;
    });

    internal Task AcknowledgeAsync(string notice) => Task.Run(() => _files.WithLock(() =>
    {
        // Another app/process may have crashed while the notice was open. Keep its newer marker.
        if (File.Exists(_markerPath) && new FileInfo(_markerPath).Length <= 256
            && File.ReadAllText(_markerPath) == notice) File.Delete(_markerPath);
    }));

    public void Dispose()
    {
        AppDomain.CurrentDomain.UnhandledException -= OnDomainException;
        TaskScheduler.UnobservedTaskException -= OnTaskException;
        if (_dispatcher is { } dispatcher) dispatcher.UnhandledException -= OnDispatcherException;
        _dispatcher = null;
    }
}
