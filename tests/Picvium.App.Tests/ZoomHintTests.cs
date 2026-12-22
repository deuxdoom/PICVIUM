using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Picvium.App.Localization;

namespace Picvium.App.Tests;

public sealed class ZoomHintTests
{
    [Theory]
    [InlineData("pdf-long.pdf")]
    [InlineData("pillow.bmp")]
    public Task FullScreenZoomShowsTheActualPercentageAndRestartsTheTwoSecondLifetime(string name)
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture(name));
                var hint = ViewerUi.Control<Border>(window, "ZoomHint");
                var text = ViewerUi.Control<TextBlock>(window, "ZoomHintText");
                ViewerUi.Key(window, Key.OemMinus, KeyModifiers.Control);
                Assert.False(hint.IsVisible);
                ViewerUi.Key(window, Key.F11);
                await ViewerUi.Settle();
                Assert.False(hint.IsVisible);
                ViewerUi.Key(window, Key.OemPlus, KeyModifiers.Control);
                await ViewerUi.Settle();
                Assert.True(hint.IsVisible);
                Assert.Equal(ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text, text.Text);
                Assert.False(hint.IsHitTestVisible);
                Assert.False(hint.Focusable);
                Assert.InRange(Assert.IsAssignableFrom<ISolidColorBrush>(hint.Background).Color.A, (byte)1, (byte)254);
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var topLeft = hint.TranslatePoint(default, host)!.Value;
                Assert.InRange(topLeft.X + hint.Bounds.Width / 2, host.Bounds.Width / 2 - 1, host.Bounds.Width / 2 + 1);
                Assert.InRange(host.Bounds.Height - topLeft.Y - hint.Bounds.Height, 47, 49);
                var point = hint.TranslatePoint(new Point(hint.Bounds.Width / 2, hint.Bounds.Height / 2), window)!.Value;
                var hit = window.InputHitTest(point);
                Assert.True(hit == host || hit is Visual visual && visual.GetVisualAncestors().Contains(host));
                ViewerUi.SaveFrame(window, "fullscreen-zoom-" + name.Replace('.', '-'));
                await Task.Delay(1100);
                ViewerUi.Key(window, Key.OemMinus, KeyModifiers.Control);
                var watch = Stopwatch.StartNew();
                Assert.Equal(ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text, text.Text);
                await Task.Delay(1100); // the first timer has expired; the second one must still be alive
                Assert.True(hint.IsVisible);
                await ViewerUi.Until(() => !hint.IsVisible);
                Assert.InRange(watch.Elapsed.TotalSeconds, 1.9, 2.9);
                Assert.Null(ViewerUi.Field<IDisposable?>(window, "_zoomHintDismissal"));
                ViewerUi.SaveFrame(window, "fullscreen-zoom-dismissed-" + name.Replace('.', '-'));
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task LeavingFullScreenLoadingAnotherPageAndClosingCancelTheHint()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            try
            {
                ViewerUi.Key(window, Key.F11);
                ViewerUi.Key(window, Key.OemPlus, KeyModifiers.Control);
                var hint = ViewerUi.Control<Border>(window, "ZoomHint");
                Assert.False(hint.IsVisible);
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-pages.pdf"));
                ViewerUi.Key(window, Key.OemPlus, KeyModifiers.Control);
                ViewerUi.Key(window, Key.D1);
                Assert.True(hint.IsVisible);
                ViewerUi.Key(window, Key.Escape);
                Assert.False(hint.IsVisible);
                Assert.Null(ViewerUi.Field<IDisposable?>(window, "_zoomHintDismissal"));
                ViewerUi.Key(window, Key.F11);
                ViewerUi.Key(window, Key.OemMinus, KeyModifiers.Control);
                Assert.True(hint.IsVisible);
                ViewerUi.Key(window, Key.PageDown);
                Assert.False(hint.IsVisible);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PagePosition").Text == "2 / 3");
                ViewerUi.Key(window, Key.OemPlus, KeyModifiers.Control);
                Assert.True(hint.IsVisible);
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                Assert.False(hint.IsVisible);
                ViewerUi.Key(window, Key.OemPlus, KeyModifiers.Control);
                Assert.True(hint.IsVisible);
                ViewerUi.Key(window, Key.D0);
                Assert.Equal(ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text, ViewerUi.Control<TextBlock>(window, "ZoomHintText").Text);
                window.Close();
                Assert.False(hint.IsVisible);
                Assert.Null(ViewerUi.Field<IDisposable?>(window, "_zoomHintDismissal"));
                await Task.Delay(2100);
            }
            finally { window.Close(); }
            return 0;
        });

    // Run once at the final checkpoint; the numeric label reuses the existing zoom formatter in every language.
    [Fact]
    public Task FinalLanguageCheckKeepsThePercentageCenteredAndUnclipped()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(640, 600);
            try
            {
                await ViewerUi.Open(window, Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", "SAMPLE_01.jpg"));
                ViewerUi.Key(window, Key.F11);
                foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                {
                    await LanguageService.ApplyAsync(language);
                    ViewerUi.Key(window, Key.OemPlus, KeyModifiers.Control);
                    await ViewerUi.Settle();
                    var hint = ViewerUi.Control<Border>(window, "ZoomHint");
                    var text = ViewerUi.Control<TextBlock>(window, "ZoomHintText");
                    var host = ViewerUi.Control<Border>(window, "ViewerHost");
                    Assert.True(hint.IsVisible);
                    Assert.Equal(ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text, text.Text);
                    Assert.True(text.DesiredSize.Width <= text.Bounds.Width + 1 && text.DesiredSize.Height <= text.Bounds.Height + 1);
                    var topLeft = hint.TranslatePoint(default, host)!.Value;
                    Assert.InRange(topLeft.X, 0, host.Bounds.Width - hint.Bounds.Width + 1);
                    Assert.InRange(topLeft.Y, host.Bounds.Height / 2, host.Bounds.Height - hint.Bounds.Height);
                    ViewerUi.SaveFrame(window, "fullscreen-zoom-" + language);
                }
            }
            finally { window.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });
}
