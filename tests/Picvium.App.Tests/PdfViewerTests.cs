using Avalonia.Controls;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Picvium.App.Localization;
using Picvium.Core.Commands;

namespace Picvium.App.Tests;

public sealed class PdfViewerTests
{
    [Fact]
    public Task LongPdfZoomRerendersVisiblePixelsAndCancelsStalePagesAndClose()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-long.pdf"));
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var detail = ViewerUi.Control<Image>(window, "PdfDetail");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                await ViewerUi.Settle();
                Assert.Equal(Math.Min(host.Bounds.Width, 300 * 110d / 72), viewer.Width, 3);
                Assert.InRange(viewer.TranslatePoint(default, host)!.Value.Y, -1, 1);
                ViewerUi.SaveFrame(window, "pdf-width-open-long");
                ViewerUi.Key(window, Key.D1);
                ViewerUi.Key(window, Key.OemPlus);
                ViewerUi.Key(window, Key.OemPlus);
                Assert.Equal(687.5, viewer.Width, 5);
                Assert.Equal(13750, viewer.Height, 5);
                Assert.Equal("150%", ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text);
                await ViewerUi.Until(() => detail.IsVisible);
                Assert.InRange(((Bitmap)detail.Source!).PixelSize.Width, (int)(687.5 * window.RenderScaling) - 1, (int)(687.5 * window.RenderScaling) + 1);
                Assert.True(((Bitmap)detail.Source!).PixelSize.Height <= Math.Ceiling(host.Bounds.Height * window.RenderScaling) + 2);
                var previous = detail.Source;
                await ViewerUi.Settle();
                ViewerUi.Drag(host, new Vector(0, 230));
                await ViewerUi.Until(() => detail.IsVisible && !ReferenceEquals(previous, detail.Source));
                ViewerUi.SaveFrame(window, "pdf-long-150-pan");
                previous = detail.Source;
                window.Width = 820;
                await ViewerUi.Until(() => detail.IsVisible && !ReferenceEquals(previous, detail.Source));
                Assert.Equal(687.5, viewer.Width, 5);
                ViewerUi.Key(window, Key.F11);
                await ViewerUi.Until(() => detail.IsVisible);
                Assert.Equal(687.5, viewer.Width, 5);
                ViewerUi.Key(window, Key.Escape);
                for (var i = 0; i < 20; i++) ViewerUi.Key(window, Key.OemPlus);
                await ViewerUi.Until(() => detail.IsVisible);
                Assert.Equal("3200%", ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text);
                Assert.InRange(((Bitmap)detail.Source!).PixelSize.Width, 1, 4096);
                Assert.InRange(((Bitmap)detail.Source!).PixelSize.Height, 1, 4096);
                ViewerUi.Key(window, Key.OemPlus); // cancel a pending refinement by opening another file
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                await Task.Delay(180);
                Assert.False(detail.IsVisible);
                Assert.Null(detail.Source);
                Assert.Equal(64 / window.RenderScaling, viewer.Width);
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-pages.pdf"));
                ViewerUi.Key(window, Key.D1);
                ViewerUi.Key(window, Key.PageDown);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PagePosition").Text == "2 / 3");
                ViewerUi.Key(window, Key.D1);
                await ViewerUi.Until(() => detail.IsVisible);
                Assert.Equal(55, viewer.Width, 5);
                Assert.Equal(48 * 110d / 72, viewer.Height, 5);
                ViewerUi.Key(window, Key.D1);
                window.Close();
                await Task.Delay(160);
                Assert.Null(detail.Source);
                Assert.Null(ViewerUi.Field<CancellationTokenSource?>(window, "_pdfDetailRequest"));
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task SuppliedPdfUsesItsPhysicalPageSizeAt150Percent()
        => ViewerUi.Run(async () =>
        {
            var path = Environment.GetEnvironmentVariable("PICVIUM_PDF_SAMPLE");
            if (string.IsNullOrEmpty(path)) return 0;
            var hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
            using var decoded = Picvium.Imaging.ImageDecoder.Decode(path, CancellationToken.None);
            var page = decoded.PdfPageSize!;
            var window = ViewerUi.Show(1400, 1000);
            try
            {
                await ViewerUi.Open(window, path);
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var detail = ViewerUi.Control<Image>(window, "PdfDetail");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                await ViewerUi.Settle();
                Assert.Equal(Math.Min(host.Bounds.Width, page.WidthPoints * 110 / 72), viewer.Width, 3);
                Assert.InRange(viewer.TranslatePoint(default, host)!.Value.Y, -1, 1);
                ViewerUi.SaveFrame(window, "pdf-edifier-open-width-max100");
                ViewerUi.Key(window, Key.D1);
                ViewerUi.Key(window, Key.OemPlus);
                ViewerUi.Key(window, Key.OemPlus);
                Assert.Equal(page.WidthPoints * 110 / 72 * 1.5, viewer.Width, 5);
                Assert.Equal(page.HeightPoints * 110 / 72 * 1.5, viewer.Height, 5);
                await ViewerUi.Until(() => detail.IsVisible);
                await ViewerUi.Settle();
                // Show the cover at the top, as in the supplied Acrobat comparison.
                ViewerUi.Drag(host, new Vector(0, viewer.Height), new Point(host.Bounds.Width / 2, host.Bounds.Height / 2));
                await ViewerUi.Until(() => detail.IsVisible);
                ViewerUi.SaveFrame(window, "pdf-edifier-150-top");
                if (Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY") is { } report)
                    File.WriteAllText(Path.Combine(report, "edifier-geometry.json"), System.Text.Json.JsonSerializer.Serialize(new
                    {
                        page.WidthPoints, page.HeightPoints, zoom = 1.5, displayDpi = 110,
                        renderScaling = window.RenderScaling, widthDip = viewer.Width, heightDip = viewer.Height,
                        widthDevicePixels = viewer.Width * window.RenderScaling,
                        regionPixels = ((Bitmap)detail.Source!).PixelSize.ToString(),
                    }));
                ViewerUi.Key(window, Key.OemPlus);
                await ViewerUi.Until(() => detail.IsVisible);
                ViewerUi.SaveFrame(window, "pdf-edifier-200");
                ViewerUi.Key(window, Key.D0);
                await ViewerUi.Until(() => detail.IsVisible);
                ViewerUi.SaveFrame(window, "pdf-edifier-fit");
                Assert.Equal(hash, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task PdfOpensAtViewportWidthAcrossPageSizesAndKeepsWholePageFitAndSmallPhotos()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            try
            {
                var path = ViewerUi.Fixture("pdf-pages.pdf");
                var before = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
                await ViewerUi.Open(window, path);
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                async Task AssertFitted(string capture)
                {
                    await ViewerUi.Settle();
                    var page = ViewerUi.Field<int>(window, "_pageIndex");
                    var widthAt100 = (page == 0 ? 48 : page == 1 ? 36 : 24) * 110d / 72;
                    Assert.Equal(Math.Min(host.Bounds.Width, widthAt100), viewer.Width, 3);
                    Assert.InRange(ViewerUi.Field<double>(window, "_zoom"), 0, 1);
                    var top = viewer.TranslatePoint(default, host)!.Value.Y;
                    var expectedTop = Math.Max(0, (host.Bounds.Height - viewer.Height) / 2);
                    Assert.InRange(top, expectedTop - 1, expectedTop + 1);
                    Assert.True(Assert.IsAssignableFrom<Bitmap>(viewer.Source).PixelSize.Width >= 1024
                        || Assert.IsAssignableFrom<Bitmap>(viewer.Source).PixelSize.Height >= 1024);
                    ViewerUi.SaveFrame(window, capture);
                }
                await AssertFitted("pdf-fit-window");
                ViewerUi.Key(window, Key.F11);
                Assert.Equal(WindowState.FullScreen, window.WindowState);
                await AssertFitted("pdf-fit-fullscreen-landscape");
                ViewerUi.Key(window, Key.PageDown);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PagePosition").Text == "2 / 3");
                await AssertFitted("pdf-fit-fullscreen-portrait");
                Assert.InRange(viewer.Width / viewer.Height, 0.749, 0.751);
                ViewerUi.Key(window, Key.PageDown);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PagePosition").Text == "3 / 3");
                await AssertFitted("pdf-fit-fullscreen-small-page");
                ViewerUi.Key(window, Key.Escape);
                Assert.NotEqual(WindowState.FullScreen, window.WindowState);
                await AssertFitted("pdf-fit-restored");
                Assert.True(window.Actions.CanExecute("view.fit"));
                ViewerUi.Key(window, Key.D0);
                await ViewerUi.Settle();
                Assert.True(viewer.Width <= host.Bounds.Width + 1 && viewer.Height <= host.Bounds.Height + 1);
                ViewerUi.Key(window, Key.D1);
                Assert.Equal(24 * 110d / 72, viewer.Width, 5);
                Assert.Equal(18 * 110d / 72, viewer.Height, 5);
                Assert.Equal(before, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                Assert.Equal(64 / window.RenderScaling, viewer.Width);
                Assert.Equal(48 / window.RenderScaling, viewer.Height);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task LongPdfOpensAtTheTopAndPanningDoesNotJumpWhenRefreshingTheView()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1000, 700);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-long.pdf"));
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                await ViewerUi.Settle();
                Assert.Equal(Math.Min(host.Bounds.Width, 300 * 110d / 72), viewer.Width, 3);
                Assert.InRange(viewer.TranslatePoint(default, host)!.Value.Y, -1, 1);
                ViewerUi.SaveFrame(window, "pdf-width-fit-long-top");
                ViewerUi.Drag(host, new Vector(0, -180));
                var top = viewer.TranslatePoint(default, host)!.Value.Y;
                Assert.InRange(top, -181, -179);
                await window.Actions.ExecuteAsync("view.smooth");
                await ViewerUi.Settle();
                Assert.Equal(top, viewer.TranslatePoint(default, host)!.Value.Y, 3);
                window.Width = 640;
                ViewerUi.Key(window, Key.I, KeyModifiers.Control);
                await ViewerUi.Settle();
                Assert.Equal(host.Bounds.Width, viewer.Width, 3);
                Assert.InRange(ViewerUi.Field<double>(window, "_zoom"), 0, .999);
                ViewerUi.Key(window, Key.I, KeyModifiers.Control);
                await ViewerUi.Settle();
                Assert.Equal(1, ViewerUi.Field<double>(window, "_zoom"), 5);
                await ViewerUi.Open(window, Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", "SAMPLE_01.jpg"));
                await ViewerUi.Settle();
                Assert.True(viewer.Width <= host.Bounds.Width + 1 && viewer.Height <= host.Bounds.Height + 1);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task PdfPagesUseExistingControlsAndLanguageChangesKeepThePage()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(toolbar: ToolbarLayout.DefaultIdsV8);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-pages.pdf"));
                var position = ViewerUi.Control<TextBlock>(window, "PagePosition");
                var previous = ViewerUi.Control<Button>(window, "PreviousPageButton");
                var next = ViewerUi.Control<Button>(window, "NextPageButton");
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                Assert.Equal("1 / 3", position.Text);
                Assert.False(previous.IsEnabled);
                await ViewerUi.Settle();
                ViewerUi.Click(next);
                await ViewerUi.Until(() => position.Text == "2 / 3");
                Assert.Equal(new byte[] { 0, 0, 255, 255 }, ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(viewer.Source), 12, 16));
                ViewerUi.Key(window, Key.PageDown);
                await ViewerUi.Until(() => position.Text == "3 / 3");
                Assert.False(next.IsEnabled);
                Assert.InRange(viewer.Width / viewer.Height, 1.332, 1.334);
                ViewerUi.Key(window, Key.PageUp);
                await ViewerUi.Until(() => position.Text == "2 / 3");
                window.Width = 640;
                foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                {
                    await LanguageService.ApplyAsync(language);
                    await ViewerUi.Settle();
                    Assert.Equal("2 / 3", position.Text);
                    Assert.Equal("PDF", ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                    Assert.True(previous.IsEnabled && next.IsEnabled);
                    ViewerUi.SaveFrame(window, "pdf-page2-" + language);
                }
                var original = viewer.Source;
                await ViewerUi.Open(window, ViewerUi.Fixture("pdf-password.pdf"));
                Assert.Same(original, viewer.Source);
                Assert.True(ViewerUi.Control<Border>(window, "StatusBanner").IsVisible);
            }
            finally { window.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });
}
