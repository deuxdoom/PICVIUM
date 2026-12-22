using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Updates;

namespace Picvium.App.Tests;

public sealed class UpdateViewerTests
{
    private static UpdateRelease Release(bool valid = true, UpdatePackageKind kind = UpdatePackageKind.Portable)
    {
        var name = UpdateRelease.PackageName(new(1, 0, 3), kind);
        return new(new(1, 0, 3), "v1.0.3", "Picvium\n• A new image viewer update\n• Preserve settings and custom themes",
            valid ? new(name, new($"https://github.com/deuxdoom/PICVIUM/releases/download/v1.0.3/{name}"), 137736877, new string('A', 64)) : null,
            valid ? null : "digest") { PackageKind = kind };
    }
    private static T Find<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("ja")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("ru")]
    public Task OfferAndReadyStatesFitNormalAndMinimumWindowInNineLanguages(string code) => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show(640, 480);
        try
        {
            await LanguageService.ApplyAsync(code);
            foreach (var width in new[] { 420, 560 })
            foreach (var kind in new[] { UpdatePackageKind.Portable, UpdatePackageKind.Installed })
            {
                var folder = Directory.CreateTempSubdirectory("picvium-update-ui-").FullName;
                try
                {
                    var release = Release(kind: kind);
                    var workspace = kind == UpdatePackageKind.Installed
                        ? Path.Combine(UpdatePlan.InstalledWorkspaceParent, Guid.NewGuid().ToString("N"))
                        : Path.Combine(folder, ".picvium-update", Guid.NewGuid().ToString("N"));
                    var plan = new UpdatePlan(folder, workspace, "1.0.2", release, 1, 1, Guid.NewGuid().ToString("N"));
                    var dialog = new UpdateWindow(new(1, 0, 2), true, _ => throw new InvalidOperationException("known offer must not refetch"),
                        (_, progress, _) => { progress.Report(new(release.Asset!.Size, true)); return Task.FromResult(plan); }, release)
                    { Width = width, Height = width == 420 ? 360 : 480 };
                    var pending = dialog.ShowDialog<UpdatePlan?>(owner);
                    await ViewerUi.Settle();
                    AssertLayout(dialog, code + " offer " + width);
                    ViewerUi.SaveFrame(dialog, $"update-offer-{kind}-{code}-{width}");
                    ViewerUi.Click(Find<Button>(dialog, "UpdatePrimary"));
                    await ViewerUi.Until(() => Find<TextBlock>(dialog, "UpdateStatus").Text == L.T(kind == UpdatePackageKind.Installed ? "update.installerReady" : "update.ready"));
                    await ViewerUi.Settle();
                    AssertLayout(dialog, code + " ready " + width);
                    Assert.DoesNotContain("0.0 /", Find<TextBlock>(dialog, "UpdateBytes").Text);
                    Assert.Equal(L.T(kind == UpdatePackageKind.Installed ? "update.openInstaller" : "update.install"), ((TextBlock)Find<Button>(dialog, "UpdatePrimary").Content!).Text);
                    ViewerUi.SaveFrame(dialog, $"update-ready-{kind}-{code}-{width}");
                    ViewerUi.Click(Find<Button>(dialog, "UpdatePrimary"));
                    Assert.Same(plan, await pending);
                    Assert.True(owner.IsVisible); // The offer never closes the viewer on its own.
                }
                finally { Directory.Delete(folder, true); }
            }
        }
        finally { foreach (var child in owner.OwnedWindows.ToArray()) child.Close(); owner.Close(); await LanguageService.ApplyAsync("ko"); }
        return 0;
    });

    [Fact]
    public Task CheckFailureCanRetryAndUnverifiedReleaseNeverDownloads() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show(); var calls = 0;
        var dialog = new UpdateWindow(new(1, 0, 2), true, _ => ++calls == 1
            ? Task.FromException<UpdateRelease?>(new HttpRequestException("offline")) : Task.FromResult<UpdateRelease?>(Release(false)),
            (_, _, _) => throw new InvalidOperationException("Unverified release must not download"));
        try
        {
            var pending = dialog.ShowDialog<UpdatePlan?>(owner);
            await ViewerUi.Until(() => Find<TextBlock>(dialog, "UpdateStatus").Text == L.T("update.failed"));
            Assert.Equal("offline", Find<TextBlock>(dialog, "UpdateDetails").Text);
            ViewerUi.Click(Find<Button>(dialog, "UpdatePrimary"));
            await ViewerUi.Until(() => Find<TextBlock>(dialog, "UpdateStatus").Text == L.T("update.unverified"));
            Assert.Equal(L.T("update.releasePage"), ((TextBlock)Find<Button>(dialog, "UpdatePrimary").Content!).Text);
            ViewerUi.Click(Find<Button>(dialog, "UpdateLater")); Assert.Null(await pending); Assert.True(owner.IsVisible);
        }
        finally { dialog.Close(); owner.Close(); }
        return 0;
    });

    [Fact]
    public Task ClosingDuringDownloadCancelsWithoutClosingViewer() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show(); var cancelled = new TaskCompletionSource();
        var dialog = new UpdateWindow(new(1, 0, 2), true, _ => Task.FromResult<UpdateRelease?>(Release()), async (_, _, token) =>
        {
            try { await Task.Delay(Timeout.Infinite, token); throw new InvalidOperationException(); }
            finally { cancelled.TrySetResult(); }
        }, Release());
        try
        {
            var pending = dialog.ShowDialog<UpdatePlan?>(owner); await ViewerUi.Settle();
            ViewerUi.Click(Find<Button>(dialog, "UpdatePrimary"));
            Assert.False(Find<Button>(dialog, "UpdatePrimary").IsEnabled);
            ViewerUi.Click(Find<Button>(dialog, "UpdateLater"));
            Assert.Null(await pending); await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2)); Assert.True(owner.IsVisible);
        }
        finally { dialog.Close(); owner.Close(); }
        return 0;
    });

    [Fact]
    public Task OpenDialogSwitchesLanguageWithoutRestart() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show();
        var dialog = new UpdateWindow(new(1, 0, 2), false, _ => Task.FromResult<UpdateRelease?>(null), (_, _, _) => throw new InvalidOperationException(), Release());
        try
        {
            var pending = dialog.ShowDialog<UpdatePlan?>(owner); await ViewerUi.Settle();
            foreach (var code in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
            {
                await LanguageService.ApplyAsync(code); await ViewerUi.Settle();
                Assert.Equal(L.T("update.title"), dialog.Title);
                Assert.Equal(L.T("update.manual"), Find<TextBlock>(dialog, "UpdateStatus").Text);
            }
            dialog.Close(); await pending;
        }
        finally { dialog.Close(); owner.Close(); await LanguageService.ApplyAsync("ko"); }
        return 0;
    });

    private static void AssertLayout(Window dialog, string context)
    {
        Dispatcher.UIThread.RunJobs();
        foreach (var text in dialog.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
        {
            Assert.True(text.TextLayout.Height <= text.Bounds.Height + 1, $"{context}: clipped height '{text.Text}'");
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1, $"{context}: clipped width '{text.Text}'");
        }
        foreach (var name in new[] { "UpdatePrimary", "UpdateLater" })
        {
            var button = Find<Button>(dialog, name); var point = button.TranslatePoint(default, dialog)!.Value;
            Assert.True(point.Y >= 0 && point.Y + button.Bounds.Height <= dialog.ClientSize.Height + 1, context + ": button outside window");
        }
    }
}
