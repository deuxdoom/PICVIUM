using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Picvium.App.Localization;

namespace Picvium.App.Tests;

public sealed class PageNavigationHintTests
{
    [Theory]
    [InlineData("pdf-pages.pdf")]
    [InlineData("pillow-3page.tif")]
    [InlineData("hand.dcx")]
    [InlineData("hand-3size.ico")]
    public Task MultipageFilesShowAClickThroughHintAndPageNavigationDismissesIt(string name)
        => ViewerUi.Run(async () =>
        {
            var path = ViewerUi.Fixture(name);
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var window = ViewerUi.Show(1000, 700);
            try
            {
                await ViewerUi.Open(window, path);
                await ViewerUi.Settle();
                await Task.Delay(450);
                var hint = ViewerUi.Control<Border>(window, "PageNavigationHint");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                Assert.True(hint.IsVisible);
                Assert.False(hint.IsHitTestVisible);
                Assert.False(hint.Focusable);
                var text = ViewerUi.Control<TextBlock>(window, "PageNavigationHintText");
                Assert.Equal("PgUp 이전 페이지  ·  PgDn 다음 페이지", text.Text);
                var center = hint.TranslatePoint(new Point(hint.Bounds.Width / 2, hint.Bounds.Height / 2), host)!.Value;
                Assert.InRange(center.X, host.Bounds.Width * .49, host.Bounds.Width * .51);
                Assert.InRange(center.Y, host.Bounds.Height * .50, host.Bounds.Height * .70);
                var at = hint.TranslatePoint(new Point(hint.Bounds.Width / 2, hint.Bounds.Height / 2), window)!.Value;
                var hit = window.InputHitTest(at);
                Assert.True(hit == host || (hit is Visual visual && visual.GetVisualAncestors().Contains(host)));
                ViewerUi.SaveFrame(window, "page-hint-" + name.Replace('.', '-'));
                var before = ViewerUi.Control<TextBlock>(window, "PagePosition").Text;
                ViewerUi.Key(window, Key.PageDown);
                Assert.False(hint.IsVisible);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PagePosition").Text != before);
                Assert.False(hint.IsVisible); // learning the key must not cover every newly displayed page
                ViewerUi.Key(window, Key.PageUp);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PagePosition").Text == before);
                Assert.False(hint.IsVisible);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                Assert.False(hint.IsVisible);
                ViewerUi.Key(window, Key.F11);
                Assert.False(hint.IsVisible);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task DisplayModeChangesRestartTheHintAndItFadesOutWithoutChangingThePage()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-pages.pdf"));
                var hint = ViewerUi.Control<Border>(window, "PageNavigationHint");
                await Task.Delay(1600);
                ViewerUi.Key(window, Key.F11);
                Assert.Equal(WindowState.FullScreen, window.WindowState);
                await Task.Delay(1700); // the original timer must not dismiss the full-screen hint
                Assert.True(hint.IsVisible);
                Assert.True(hint.Opacity > .9);
                ViewerUi.SaveFrame(window, "page-hint-fullscreen");
                await ViewerUi.Until(() => !hint.IsVisible);
                ViewerUi.SaveFrame(window, "page-hint-fullscreen-dismissed");
                Assert.Equal("1 / 3", ViewerUi.Control<TextBlock>(window, "PagePosition").Text);
                ViewerUi.Key(window, Key.Escape);
                Assert.NotEqual(WindowState.FullScreen, window.WindowState);
                Assert.True(hint.IsVisible);
                await ViewerUi.Settle();
                ViewerUi.SaveFrame(window, "page-hint-restored");
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-password.pdf"));
                Assert.False(hint.IsVisible);
                var status = ViewerUi.Control<Border>(window, "StatusBanner");
                Assert.True(status.IsVisible);
                await Task.Delay(3500);
                Assert.True(status.IsVisible);
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-pages.pdf"));
                Assert.True(hint.IsVisible);
            }
            finally { window.Close(); }
            await Task.Delay(3500); // closing cancels pending callbacks, too
            return 0;
        });

    // Run once at the final verification checkpoint, separately from the default-language functional tests.
    [Fact]
    public Task FinalLanguageCheckWrapsWithinNarrowViewerAndSwitchesImmediately()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(640, 600);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-pages.pdf"));
                ViewerUi.Key(window, Key.I, KeyModifiers.Control); // metadata leaves half of a narrow viewer
                Assert.True(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                {
                    await LanguageService.ApplyAsync(language);
                    foreach (var full in new[] { false, true })
                    {
                        // Reopen in each mode so its brief lifetime cannot race font loading/capture.
                        if ((window.WindowState == WindowState.FullScreen) != full) ViewerUi.Key(window, Key.F11);
                        await ViewerUi.Open(window, ViewerUi.Fixture("pdf-pages.pdf"));
                        await ViewerUi.Settle();
                        await Task.Delay(450);
                        var hint = ViewerUi.Control<Border>(window, "PageNavigationHint");
                        var text = ViewerUi.Control<TextBlock>(window, "PageNavigationHintText");
                        var host = ViewerUi.Control<Border>(window, "ViewerHost");
                        Assert.True(hint.IsVisible);
                        Assert.Equal(Strings.Localizer["viewer.pageNavigationHint"], text.Text);
                        Assert.Contains("PgUp", text.Text);
                        Assert.Contains("PgDn", text.Text);
                        Assert.True(text.DesiredSize.Width <= text.Bounds.Width + 1);
                        Assert.True(text.DesiredSize.Height <= text.Bounds.Height + 1);
                        var topLeft = hint.TranslatePoint(default, host)!.Value;
                        Assert.InRange(topLeft.X, 0, host.Bounds.Width - hint.Bounds.Width + 1);
                        Assert.InRange(topLeft.Y, 0, host.Bounds.Height - hint.Bounds.Height + 1);
                        ViewerUi.SaveFrame(window, $"page-hint-{language}-{(full ? "full" : "narrow")}");
                    }
                    if (window.WindowState == WindowState.FullScreen) ViewerUi.Key(window, Key.Escape);
                }
            }
            finally { window.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });
}
