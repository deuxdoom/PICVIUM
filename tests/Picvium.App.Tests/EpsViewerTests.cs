using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;

namespace Picvium.App.Tests;

public sealed class EpsViewerTests
{
    [Fact]
    public Task PreviewNoticeSurvivesNineLanguageChangesAndFitsNarrowWindow()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("eps-tiff.eps"));
                Assert.Equal("EPS", ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                Assert.Equal(new byte[] { 255, 0, 0, 255 }, ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(viewer.Source), 8, 8));
                Assert.False(ViewerUi.Control<StackPanel>(window, "PageControls").IsVisible);
                var banner = ViewerUi.Control<Border>(window, "PreviewBanner");
                var label = banner.GetVisualDescendants().OfType<TextBlock>().Single();
                window.Width = 640;
                window.Height = 400;
                foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                {
                    await LanguageService.ApplyAsync(language);
                    await ViewerUi.Settle();
                    Assert.True(banner.IsVisible);
                    Assert.Equal(L.T("info.preview"), ViewerUi.Control<TextBlock>(window, "DepthInfo").Text);
                    Assert.Equal(L.T("info.previewTip"), label.Text);
                    var origin = label.TranslatePoint(new Point(), window)!.Value;
                    Assert.True(origin.X >= 0 && origin.X + label.Bounds.Width <= window.ClientSize.Width);
                    Assert.True(label.TextLayout.Height <= label.Bounds.Height + 1);
                    ViewerUi.SaveFrame(window, "eps-preview-" + language);
                }
                await ViewerUi.Open(window, ViewerUi.Fixture("eps-wmf.eps"));
                Assert.True(banner.IsVisible);
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                Assert.False(banner.IsVisible);
            }
            finally { window.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });
}
