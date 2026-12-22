using Avalonia.Controls;
using Avalonia.VisualTree;
using Picvium.App.Diagnostics;
using Picvium.App.Localization;

namespace Picvium.App.Tests;

public sealed class CrashDiagnosticsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-crash-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);
    private static T Find<T>(Window dialog, string name) where T : Control
        => dialog.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    [Fact]
    public async Task FatalRecordSurvivesRestartIsDeduplicatedAndAcknowledgesOnlyTheSameCrash()
    {
        using var log = new LocalLog(_folder);
        using (var first = new CrashDiagnostics(log))
        {
            Assert.Null(await first.ReadPreviousCrashAsync());
            first.RecordFatal("Application", new InvalidOperationException("fatal-first"));
            first.RecordFatal("AppDomain.UnhandledException", new InvalidOperationException("duplicate"));
        }
        using var restarted = new CrashDiagnostics(log);
        var notice = Assert.IsType<string>(await restarted.ReadPreviousCrashAsync());
        var text = await File.ReadAllTextAsync(Path.Combine(_folder, "picvium.log"), TestContext.Current.CancellationToken);
        Assert.Contains("fatal-first", text);
        Assert.DoesNotContain("duplicate", text);
        using (var anotherProcess = new CrashDiagnostics(log))
            anotherProcess.RecordFatal("Dispatcher.UnhandledException", new IOException("fatal-second"));
        await restarted.AcknowledgeAsync(notice);
        var newer = Assert.IsType<string>(await restarted.ReadPreviousCrashAsync());
        Assert.NotEqual(notice, newer);
        await restarted.AcknowledgeAsync(newer);
        Assert.Null(await restarted.ReadPreviousCrashAsync());
        Assert.False(File.Exists(Path.Combine(_folder, "crash.pending")));
    }

    [Fact]
    public async Task ForeignMarkerAndInaccessibleDirectoryArePreservedWithoutThrowing()
    {
        using var log = new LocalLog(_folder);
        using var diagnostics = new CrashDiagnostics(log);
        var marker = Path.Combine(_folder, "crash.pending");
        await File.WriteAllTextAsync(marker, "unrecognized user content", TestContext.Current.CancellationToken);
        Assert.Null(await diagnostics.ReadPreviousCrashAsync());
        await diagnostics.AcknowledgeAsync("not the marker");
        Assert.Equal("unrecognized user content", await File.ReadAllTextAsync(marker, TestContext.Current.CancellationToken));
        var blocked = Path.Combine(_folder, "blocked");
        await File.WriteAllTextAsync(blocked, "keep", TestContext.Current.CancellationToken);
        using var blockedLog = new LocalLog(blocked);
        using var blockedDiagnostics = new CrashDiagnostics(blockedLog);
        blockedDiagnostics.RecordFatal("failure", new IOException("disk unavailable"));
        Assert.Null(await blockedDiagnostics.ReadPreviousCrashAsync());
        Assert.Equal("keep", await File.ReadAllTextAsync(blocked, TestContext.Current.CancellationToken));
    }

    [Fact]
    public Task RestartNoticeShowsLocalLogLocationAndClosesWithoutReappearing() => ViewerUi.Run(async () =>
    {
        using var log = new LocalLog(_folder);
        using var previous = new CrashDiagnostics(log);
        previous.RecordFatal("test", new InvalidOperationException("previous-run"));
        using var restarted = new CrashDiagnostics(log);
        var window = ViewerUi.Show(640, 600);
        try
        {
            var showing = CrashNotice.ShowPreviousCrashAsync(window, restarted);
            await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
            var dialog = window.OwnedWindows.Single();
            await ViewerUi.Settle();
            Assert.Equal(L.T("diagnostics.crashTitle"), dialog.Title);
            var message = Find<TextBlock>(dialog, "ChoiceMessage");
            Assert.Contains(_folder, message.Text);
            Assert.Contains("자동으로 전송되지 않습니다", message.Text);
            Assert.True(message.DesiredSize.Width <= message.Bounds.Width + 1);
            Assert.True(message.DesiredSize.Height <= message.Bounds.Height + 1);
            ViewerUi.SaveFrame(dialog, "crash-notice-ko");
            ViewerUi.Click(Find<Button>(dialog, "ChoiceButton0"));
            await showing;
            Assert.Null(await restarted.ReadPreviousCrashAsync());
            await CrashNotice.ShowPreviousCrashAsync(window, restarted);
            Assert.Empty(window.OwnedWindows);
        }
        finally { window.Close(); }
        return 0;
    });

    // Explicitly selected once after implementation, together with the final catalog validation.
    [Fact]
    public Task FinalLanguageCheckKeepsCrashNoticeReadable() => ViewerUi.Run(async () =>
    {
        using var log = new LocalLog(_folder);
        var window = ViewerUi.Show(640, 600);
        try
        {
            foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
            {
                await LanguageService.ApplyAsync(language);
                using var diagnostics = new CrashDiagnostics(log);
                diagnostics.RecordFatal("language-check", new Exception("fixture"));
                var showing = CrashNotice.ShowPreviousCrashAsync(window, diagnostics);
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                var dialog = window.OwnedWindows.Single();
                await ViewerUi.Settle();
                var message = Find<TextBlock>(dialog, "ChoiceMessage");
                Assert.Equal(L.F("diagnostics.crashMessage", _folder), message.Text);
                Assert.True(message.DesiredSize.Width <= message.Bounds.Width + 1);
                Assert.True(message.DesiredSize.Height <= message.Bounds.Height + 1);
                Assert.True(dialog.Bounds.Width <= window.Screens.Primary!.WorkingArea.Width / window.RenderScaling);
                Assert.True(dialog.Bounds.Height <= window.Screens.Primary!.WorkingArea.Height / window.RenderScaling);
                ViewerUi.SaveFrame(dialog, "crash-notice-" + language);
                ViewerUi.Click(Find<Button>(dialog, "ChoiceButton0"));
                await showing;
            }
        }
        finally { window.Close(); await LanguageService.ApplyAsync("ko"); }
        return 0;
    });
}
