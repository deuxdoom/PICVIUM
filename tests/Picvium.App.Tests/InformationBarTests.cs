using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Picvium.App.Tests;

public sealed class InformationBarTests
{
    [Fact]
    public Task RealJpegPngWebpAvifTiffAndPsdOpenConsecutivelyAndRender()
        => ViewerUi.Run(async () =>
        {
            string[] names = ["SAMPLE_01.jpg", "SAMPLE_09.png", "SAMPLE_08.webp", "SAMPLE_07.avif", "SAMPLE_10.tif", "SAMPLE_06.psd"];
            string[] formats = ["JPEG", "PNG", "WebP", "AVIF", "TIFF", "PSD"];
            var folder = Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE");
            var hashes = names.Select(name => SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, name)))).ToArray();
            var report = new List<object>();
            var window = ViewerUi.Show(1200, 800);
            try
            {
                for (var i = 0; i < names.Length; i++)
                {
                    var elapsed = System.Diagnostics.Stopwatch.StartNew();
                    await ViewerUi.Open(window, Path.Combine(folder, names[i]));
                    await ViewerUi.Settle();
                    var viewer = ViewerUi.Control<Image>(window, "Viewer");
                    Assert.True(viewer.IsVisible);
                    var bitmap = Assert.IsAssignableFrom<Avalonia.Media.Imaging.Bitmap>(viewer.Source);
                    Assert.Equal(formats[i], ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                    Assert.Equal(names[i] + " - Picvium", window.Title);
                    Assert.True(viewer.Width > 0 && viewer.Height > 0);
                    Assert.False(ViewerUi.Control<Border>(window, "StatusBanner").IsVisible);
                    elapsed.Stop();
                    report.Add(new { file = names[i], format = formats[i], milliseconds = elapsed.Elapsed.TotalMilliseconds,
                        pixels = new { width = bitmap.PixelSize.Width, height = bitmap.PixelSize.Height },
                        display = new { width = viewer.Width, height = viewer.Height } });
                    ViewerUi.SaveFrame(window, "real-open-" + formats[i]);
                    Assert.Equal(hashes[i], SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, names[i]))));
                }
                if (Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY") is { } output)
                    File.WriteAllText(Path.Combine(output, "real-opens.json"), System.Text.Json.JsonSerializer.Serialize(report));
            }
            finally { window.Close(); }
            return 0;
        });

    [Theory]
    // SAMPLE set of 2026-10-14 (user replaced): values measured independently with Pillow 12.3 and the AVIF pixi box.
    [InlineData("SAMPLE_01.jpg", "4912 × 3264 (16.03 MP)", "JPEG", "24 bit", "2012-10-03 16:51:21")]
    [InlineData("SAMPLE_06.psd", "1920 × 1080 (2.07 MP)", "PSD", "24 bit", null)] // header: 3 channels, 8 bit, RGB
    [InlineData("SAMPLE_07.avif", "1920 × 1279 (2.46 MP)", "AVIF", "24 bit", "2026-10-11 16:03:19 +09:00")]
    [InlineData("SAMPLE_08.webp", "3840 × 2160 (8.29 MP)", "WebP", "24 bit", null)] // EXIF DateTime only, no DateTimeOriginal
    [InlineData("SAMPLE_09.png", "1800 × 1200 (2.16 MP)", "PNG", "24 bit", null)]
    [InlineData("SAMPLE_10.tif", "2172 × 1447 (3.14 MP)", "TIFF", "24 bit", null)]
    public Task RealSampleInformationAndSourceArePreserved(string name, string dimensions, string format, string depth, string? captured)
        => ViewerUi.Run(async () =>
        {
            var path = Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", name);
            var source = new FileInfo(path);
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await ViewerUi.Open(window, path);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(dimensions, ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
                Assert.Equal(format, ViewerUi.Control<TextBlock>(window, "FormatInfo").Text);
                Assert.Equal(depth, ViewerUi.Control<TextBlock>(window, "DepthInfo").Text);
                Assert.Equal(name, ViewerUi.Control<TextBlock>(window, "InformationFileName").Text);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text == ViewerUi.FilePosition(path));
                var date = ViewerUi.Control<TextBlock>(window, "ModifiedDateInfo");
                Assert.Equal($"{source.LastWriteTime:yyyy-MM-dd HH:mm:ss}", date.Text);
                Assert.Contains("촬영(EXIF): " + (captured ?? "없음"), Assert.IsType<string>(ToolTip.GetTip(date)));
                Assert.Equal(Picvium.Core.Viewing.ImageInfoText.FileSize(source.Length), ViewerUi.Control<TextBlock>(window, "SizeInfo").Text);
                Assert.Matches(@"^\d+(\.\d+)? (KB|MB)$", ViewerUi.Control<TextBlock>(window, "SizeInfo").Text);
                var info = ViewerUi.Control<Border>(window, "ImageInformationBar");
                var tooltip = Assert.IsType<string>(ToolTip.GetTip(info));
                Assert.Contains(path, tooltip);
                Assert.Contains("생성(파일 시스템)", tooltip);
                Assert.Contains("수정(파일 시스템)", tooltip);
                Assert.True(info.IsVisible);
                Assert.True(date.IsVisible);
                Assert.Equal(Color.Parse("#0B0F14"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Foreground).Color);
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var initialWidth = viewer.Width;
                window.Width = 640; window.Height = 480;
                Dispatcher.UIThread.RunJobs();
                Assert.Null(window.FindControl<TextBlock>("CreatedDateInfo")); // creation/capture dates live in the EXIF panel
                InformationDateLayoutTests.VerifyOrderAndBounds(window);
                Assert.True(viewer.Width <= initialWidth);
                Assert.True(viewer.Width <= ViewerUi.Control<Border>(window, "ViewerHost").Bounds.Width);
                var file = ViewerUi.Control<TextBlock>(window, "InformationFileName");
                Assert.True(file.Bounds.Width >= 96);
                Assert.Equal(TextTrimming.CharacterEllipsis, file.TextTrimming);
                var position = ViewerUi.Control<TextBlock>(window, "PositionInfo");
                Assert.True(position.Bounds.Width > 0);
                Assert.True(position.TranslatePoint(new Point(position.Bounds.Width, 0), info)!.Value.X <=
                    file.TranslatePoint(new Point(), info)!.Value.X);
                if (name == "픽셀 아트 치즈 플래터.png")
                {
                    ViewerUi.SaveFrame(window, "sample-cheese-640");
                    if (ViewerUi.NativeDesktop) await Task.Delay(500);
                }
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
                Assert.Equal(source.LastWriteTimeUtc, File.GetLastWriteTimeUtc(path));
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task EmptyViewerHasSeparateMenuToolbarAndBottomInformationAndMouseCanOpenTheMenuAndCloseTheWindow()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(640, 480);
            try
            {
                await Task.Delay(100); // let the real compositor publish its initial hit-test scene
                var title = ViewerUi.Control<Border>(window, "TitleBar");
                var open = ViewerUi.Control<Button>(window, "OpenButton");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var info = ViewerUi.Control<Border>(window, "ImageInformationBar");
                var menu = window.GetVisualDescendants().OfType<Menu>().Single();
                var titleBottom = title.TranslatePoint(new Point(0, title.Bounds.Height), window)!.Value.Y;
                var menuTop = menu.TranslatePoint(new Point(), window)!.Value.Y;
                var toolbarTop = open.TranslatePoint(new Point(), window)!.Value.Y;
                Assert.True(titleBottom <= menuTop);
                Assert.True(menuTop + menu.Bounds.Height <= toolbarTop);
                Assert.True(toolbarTop + open.Bounds.Height <= host.TranslatePoint(new Point(), window)!.Value.Y);
                Assert.Equal(window.ClientSize.Height, info.TranslatePoint(new Point(0, info.Bounds.Height), window)!.Value.Y, 1);
                Assert.Equal("이미지 없음", ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
                // The View menu is always there (zoom, full screen, bars); image commands wait for an image.
                Assert.True(ViewerUi.Control<MenuItem>(window, "ViewMenu").IsVisible);
                Assert.False(ViewerUi.Control<MenuItem>(window, "ZoomInMenu").IsEnabled);
                Assert.False(ViewerUi.Control<Button>(window, "ZoomInButton").IsEnabled);
                Assert.False(ViewerUi.Control<MenuItem>(window, "PlayPauseMenu").IsVisible);
                Assert.False(ViewerUi.Control<MenuItem>(window, "PreviousPageMenu").IsVisible);
                var fileMenu = (MenuItem)menu.Items[0]!;
                ViewerUi.Click(fileMenu);
                Assert.True(fileMenu.IsSubMenuOpen);
                Assert.True(ViewerUi.Control<MenuItem>(window, "OpenMenu").IsVisible);
                Assert.Equal(Key.O, ViewerUi.Control<MenuItem>(window, "OpenMenu").InputGesture!.Key);
                ViewerUi.SaveFrame(window, "empty-menu");
                if (ViewerUi.NativeDesktop) await Task.Delay(500);
                var closed = false;
                window.Closed += (_, _) => closed = true;
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ExitMenu"));
                Assert.True(closed);
            }
            finally { window.Close(); }
            return 0;
        });
}
