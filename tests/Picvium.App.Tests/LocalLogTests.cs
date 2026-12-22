using System.Diagnostics;
using System.Text;
using Picvium.App.Diagnostics;

namespace Picvium.App.Tests;

public sealed class LocalLogTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-logs-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ExistingTraceWarningsAndErrorsReachUtf8LogWithSeverityTimestampAndStack()
    {
        using var log = LocalLog.Start(_folder);
        Trace.TraceWarning("diagnostic-warning 한글");
        try { throw new InvalidOperationException("diagnostic-failure"); }
        catch (Exception ex) { Trace.TraceError($"decode: {ex}"); }
        await log.DrainAsync();
        var text = await File.ReadAllTextAsync(Path.Combine(_folder, "picvium.log"), TestContext.Current.CancellationToken);
        Assert.Contains($"PICVIUM {typeof(MainWindow).Assembly.GetName().Version} started", text);
        Assert.Contains("[Warning] pid=", text);
        Assert.Contains("diagnostic-warning 한글", text);
        Assert.Contains("[Error] pid=", text);
        Assert.Contains("System.InvalidOperationException: diagnostic-failure", text);
        Assert.Contains(nameof(ExistingTraceWarningsAndErrorsReachUtf8LogWithSeverityTimestampAndStack), text);
        Assert.Matches(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}\+00:00", text);
    }

    [Fact]
    public async Task RotationKeepsOnlyTheBudgetAndNewestRecordsWithoutTouchingOtherFiles()
    {
        var retained = Path.Combine(_folder, "user-file.txt");
        await File.WriteAllTextAsync(retained, "keep", TestContext.Current.CancellationToken);
        using var log = new LocalLog(_folder, fileSizeLimit: 1024, fileCount: 3);
        for (var index = 0; index < 30; index++)
        {
            log.WriteLine($"entry-{index:D2} " + new string('x', 650));
            await log.DrainAsync();
        }
        var files = Directory.GetFiles(_folder, "*.log");
        Assert.Equal(3, files.Length);
        Assert.All(files, file => Assert.InRange(new FileInfo(file).Length, 1, 1024));
        Assert.Contains("entry-29", await File.ReadAllTextAsync(Path.Combine(_folder, "picvium.log"), TestContext.Current.CancellationToken));
        Assert.Contains("entry-27", await File.ReadAllTextAsync(Path.Combine(_folder, "picvium.2.log"), TestContext.Current.CancellationToken));
        Assert.Equal("keep", await File.ReadAllTextAsync(retained, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConcurrentWritersUseCompleteRecordsAndOneSharedRotationBudget()
    {
        using var first = new LocalLog(_folder, fileSizeLimit: 8192, fileCount: 2);
        using var second = new LocalLog(_folder, fileSizeLimit: 8192, fileCount: 2);
        await Task.WhenAll(Enumerable.Range(0, 100).Select(index => Task.Run(() =>
            (index % 2 == 0 ? first : second).WriteLine($"record-{index:D3}"), TestContext.Current.CancellationToken)));
        await Task.WhenAll(first.DrainAsync(), second.DrainAsync());
        var lines = Directory.GetFiles(_folder, "*.log").SelectMany(File.ReadAllLines).ToArray();
        Assert.Equal(100, lines.Length);
        Assert.All(lines, line => Assert.Matches(@"\[Information\] pid=\d+ record-\d{3}$", line));
        Assert.Equal(100, lines.Distinct().Count());
        Assert.True(Directory.GetFiles(_folder, "*.log").Length <= 2);
    }

    [Fact]
    public async Task BlockedPathDoesNotThrowOrChangeTheExistingFileAndCriticalWriteIsBestEffort()
    {
        var blocked = Path.Combine(_folder, "file");
        await File.WriteAllTextAsync(blocked, "preserve", TestContext.Current.CancellationToken);
        using var log = new LocalLog(blocked);
        log.WriteLine("no access");
        await log.DrainAsync();
        Assert.False(log.WriteCritical("fatal", new IOException("failure")));
        Assert.Equal("preserve", await File.ReadAllTextAsync(blocked, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task LargeMessagesStayBoundedAndCriticalRecordsAreWrittenBeforeReturning()
    {
        using var log = new LocalLog(_folder);
        log.WriteLine(new string('한', 100_000));
        await log.DrainAsync();
        Assert.True(log.WriteCritical("domain", new InvalidOperationException("last-chance")));
        var file = Path.Combine(_folder, "picvium.log");
        var bytes = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        Assert.InRange(bytes.Length, 1, 16 * 1024);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        Assert.Contains("[truncated]", text);
        Assert.Contains("[Critical]", text);
        Assert.Contains("domain: System.InvalidOperationException: last-chance", text);
    }
}
