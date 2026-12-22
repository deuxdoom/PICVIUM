using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Picvium.App;

namespace Picvium.App.Tests;

public sealed class VectorViewerTests
{
    [Theory]
    [InlineData("vector-shapes.svg", "SVG")]
    [InlineData("vector-shapes.svgz", "SVGZ")]
    [InlineData("vector-inline.svg", "SVG")]
    [InlineData("vector-hand.wmf", "WMF")]
    [InlineData("vector-gdi.emf", "EMF")]
    [InlineData("vector-plus.emf", "EMF")]
    [InlineData("vector-dual.emf", "EMF")]
    [InlineData("vector-effects.svg", "SVG")]
    [InlineData("pdf-pages.pdf", "PDF")]
    public async Task VectorOpensThroughTheAppWithRenderedPixelsAndRealInformation(string name, string format)
    {
        await ViewerUi.Run(async () =>
        {
            var path = ViewerUi.Fixture(name);
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var modified = File.GetLastWriteTimeUtc(path);
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, path);
                Dispatcher.UIThread.RunJobs();
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                Assert.True(viewer.IsVisible);
                // The independent PDF fixture is 48×36pt. Viewer PDF units use 110 DIP/inch (D-147).
                var expectedWidth = format == "PDF" ? 48 * 110d / 72 : 64 / window.RenderScaling;
                var expectedHeight = format == "PDF" ? 36 * 110d / 72 : 48 / window.RenderScaling;
                Assert.Equal(expectedWidth, viewer.Width, 5);
                Assert.Equal(expectedHeight, viewer.Height, 5);
                Assert.Equal(format, ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                Assert.Equal("벡터", ViewerUi.Control<TextBlock>(window, "DepthInfo").Text);
                Assert.Equal("100%", ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text);
                Assert.False(ViewerUi.Control<Border>(window, "StatusBanner").IsVisible);
                using var frame = ViewerUi.Capture(window);
                Assert.NotNull(frame);
                var origin = viewer.TranslatePoint(new Point(), window)!.Value;
                var sample = ViewerUi.Pixel(frame, (int)(origin.X * window.RenderScaling) + (name == "vector-inline.svg" ? 32 : 8),
                    (int)(origin.Y * window.RenderScaling) + (name == "vector-inline.svg" ? 24 : 8));
                Assert.True(sample[0] > 180 && sample[1] < 80 && sample[2] < 80, $"Rendered red quadrant: {string.Join(',', sample)}");
                window.Width = 640;
                window.Height = 480;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(expectedWidth, viewer.Width, 5);
                Assert.Equal(expectedHeight, viewer.Height, 5);
                ViewerUi.SaveFrame(window, name.Replace('.', '-') + "-640");
                if (ViewerUi.NativeDesktop) await Task.Delay(500);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
                Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
            }
            finally { window.Close(); }
            return 0;
        });
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><script/></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='64' height='48'><image href='https://example.invalid/x.png'/></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='64' height='48'><text><textPath href='#p'>ABC</textPath></text></svg>")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'")]
    public async Task RejectedVectorShowsAnErrorAndPreservesThePreviousImage(string svg)
    {
        await ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-ui-vector-");
            var path = Path.Combine(folder.FullName, "rejected.svg");
            File.WriteAllText(path, svg);
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("vector-shapes.svg"));
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var previous = viewer.Source;
                await ViewerUi.Open(window, path);
                Assert.Same(previous, viewer.Source);
                Assert.True(ViewerUi.Control<Border>(window, "StatusBanner").IsVisible);
                Assert.Equal("vector-shapes.svg", ViewerUi.Control<TextBlock>(window, "InformationFileName").Text);
                await ViewerUi.Settle();
                var reason = svg.Contains("textPath", StringComparison.Ordinal) ? "textpath" :
                    svg.Contains("<script", StringComparison.Ordinal) ? "script" :
                    svg.Contains("https:", StringComparison.Ordinal) ? "external" : "corrupt";
                ViewerUi.SaveFrame(window, "vector-rejected-" + reason);
            }
            finally { window.Close(); folder.Delete(true); }
            return 0;
        });
    }
}
