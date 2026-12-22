using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Picvium.App.Platform;
using Picvium.Core.Viewing;

namespace Picvium.App.Tests;

public sealed class InformationDateLayoutTests
{
    // T-UI-06 order: [i/n] | name | resolution bits format | size | modified | zoom.
    private static readonly string[] Order = ["PositionInfo", "InformationSeparator1", "InformationFileName", "InformationSeparator2",
        "DimensionsInfo", "DepthInfo", "FormatInfo", "InformationSeparator3", "SizeInfo", "InformationSeparator4",
        "ModifiedDateInfo", "InformationSeparator5", "ZoomInfo"];

    [Fact]
    public Task StatusBarKeepsTheUserOrderWithModifiedDateLongNameAndPagePosition()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-dates-").FullName;
            var path = Path.Combine(folder, "촬영 정보가 없는 긴 이름의 다중 페이지 이미지와 일본어 日本語_1.tiff");
            File.Copy(ViewerUi.Fixture("pillow-3page.tif"), path);
            var modified = new DateTime(2023, 4, 5, 6, 7, 8, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, modified);
            var window = ViewerUi.Show(1700, 800);
            try
            {
                await ViewerUi.Open(window, path);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text?.StartsWith("[1/1]") == true);
                await ViewerUi.Settle();
                var bar = ViewerUi.Control<Border>(window, "ImageInformationBar");
                var actual = FileTimestamps.Read(new FileInfo(path));
                Assert.Equal(new DateTimeOffset(modified), actual.ModifiedAt);
                if (OperatingSystem.IsWindows()) Assert.NotNull(actual.CreatedAt);
                var written = ViewerUi.Control<TextBlock>(window, "ModifiedDateInfo");
                Assert.Equal(ImageInfoText.Date(actual.ModifiedAt!.Value.ToLocalTime()), written.Text);
                Assert.Null(window.FindControl<TextBlock>("DateInfo"));
                Assert.Null(window.FindControl<TextBlock>("CreatedDateInfo"));
                var dates = Assert.IsType<string>(ToolTip.GetTip(written));
                Assert.Contains("촬영(EXIF): 없음", dates);
                Assert.Contains("생성(파일 시스템): ", dates);
                Assert.Contains("수정(파일 시스템): " + ImageInfoText.Date(actual.ModifiedAt!.Value.ToLocalTime(), true), dates);
                var size = ViewerUi.Control<TextBlock>(window, "SizeInfo");
                Assert.EndsWith(" KB", size.Text);
                Assert.Equal(ImageInfoText.ExactBytes(new FileInfo(path).Length) + " 바이트", ToolTip.GetTip(size));
                var tooltip = Assert.IsType<string>(ToolTip.GetTip(bar));
                Assert.Contains(path, tooltip);
                Assert.Contains("촬영(EXIF): 없음", tooltip);
                // Wide: every field and every divider is shown, in the user's order.
                foreach (var name in Order) Assert.True(ViewerUi.Control<Control>(window, name).IsVisible, name);
                VerifyOrderAndBounds(window);
                var wideName = ViewerUi.Control<TextBlock>(window, "InformationFileName").Bounds.Width;
                ViewerUi.SaveFrame(window, "status-wide");

                // The zoom field follows zoom changes in place.
                ViewerUi.Key(window, Key.D1);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text == "100%");
                VerifyOrderAndBounds(window);
                ViewerUi.Key(window, Key.D0);

                window.Width = 640;
                await ViewerUi.Settle();
                VerifyOrderAndBounds(window);
                var file = ViewerUi.Control<TextBlock>(window, "InformationFileName");
                Assert.True(file.Bounds.Width < wideName - 1, $"the long name is trimmed ({file.Bounds.Width} vs {wideName})");
                Assert.Equal(path, ToolTip.GetTip(file));
                Assert.Equal(tooltip, ToolTip.GetTip(bar));
                ViewerUi.SaveFrame(window, "status-narrow");
                var pageCount = ViewerUi.Field<int>(window, "_pageCount");
                Assert.True(pageCount > 1);
                ViewerUi.Key(window, Key.PageDown);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text == $"[1/1] · 페이지 2/{pageCount}");
                Assert.Equal($"폴더의 이미지 1 / 1 · 페이지 2 / {pageCount}", ToolTip.GetTip(ViewerUi.Control<TextBlock>(window, "PositionInfo")));
                VerifyOrderAndBounds(window);
                Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
                window.Width = 1700;
                await ViewerUi.Settle();
                Assert.True(written.IsVisible && size.IsVisible);
                VerifyOrderAndBounds(window);
            }
            finally { window.Close(); Directory.Delete(folder, true); }
            return 0;
        });

    /// <summary>Visible fields follow the user order without overlap, inside the bar, on one text centre line.</summary>
    internal static void VerifyOrderAndBounds(Picvium.App.MainWindow window)
    {
        var bar = ViewerUi.Control<Border>(window, "ImageInformationBar");
        var file = ViewerUi.Control<TextBlock>(window, "InformationFileName");
        Assert.True(file.Bounds.Width >= 95.5, $"file name {file.Bounds.Width}");
        var right = 0.0;
        double? centre = null;
        var previousWasSeparator = true;
        foreach (var name in Order)
        {
            var field = ViewerUi.Control<Control>(window, name);
            if (!field.IsVisible || field.Bounds.Width <= 0) continue;
            var left = field.TranslatePoint(default, bar)!.Value.X;
            Assert.True(left >= right - 0.5, $"{name} overlaps the previous field ({left} < {right})");
            right = field.TranslatePoint(new Point(field.Bounds.Width, 0), bar)!.Value.X;
            Assert.InRange(right, 0, bar.Bounds.Width + 0.5);
            var middle = field.TranslatePoint(new Point(0, field.Bounds.Height / 2), bar)!.Value.Y;
            centre ??= middle;
            Assert.InRange(middle, centre.Value - 0.75, centre.Value + 0.75);
            var separator = field is Border;
            Assert.False(separator && previousWasSeparator, $"{name}: two dividers in a row or a leading divider");
            previousWasSeparator = separator;
        }
        Assert.False(previousWasSeparator && right > 0, "trailing divider");
        Assert.Equal(VerticalAlignment.Center, ViewerUi.Control<Border>(window, "InformationSeparator1").VerticalAlignment);
    }
}
