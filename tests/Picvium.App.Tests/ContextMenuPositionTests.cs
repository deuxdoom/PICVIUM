using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Picvium.App.Tests;

public sealed class ContextMenuPositionTests
{
    [Fact]
    public Task CanvasMarginsNestedOverlayAndReopenUseWindowPointerCoordinates()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            var measurements = new List<object>();
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg")); await ViewerUi.Settle();
                var host = ViewerUi.Control<Border>(window, "ViewerHost"); var menu = ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu");
                async Task Check(Control target, Point local, string name)
                {
                    var expected = target.TranslatePoint(local, window)!.Value;
                    var screen = window.PointToScreen(expected);
                    ViewerUi.RightClick(target, local); await ViewerUi.Settle();
                    Assert.True(menu.IsOpen); Assert.Same(window, menu.PlacementTarget);
                    var anchor = Assert.IsType<Rect>(menu.PlacementRect);
                    Assert.True(anchor.Width > 0 && anchor.Height > 0);
                    Assert.InRange(Math.Abs(anchor.X - expected.X), 0, 0.5); Assert.InRange(Math.Abs(anchor.Y - expected.Y), 0, 0.5);
                    var popup = TopLevel.GetTopLevel(menu)!; var origin = popup.PointToScreen(default);
                    var bounds = popup.Bounds.Size;
                    if (ViewerUi.NativeDesktop && window.Screens.ScreenFromPoint(screen) is { } monitor)
                    {
                        var work = monitor.WorkingArea;
                        var pixelWidth = bounds.Width * popup.RenderScaling; var pixelHeight = bounds.Height * popup.RenderScaling;
                        // Account for OS edge flip/slide; in ample horizontal space the left edge must equal pointer X.
                        if (screen.X + pixelWidth < work.Right - 12) Assert.True(Math.Abs(origin.X - screen.X) <= 3,
                            $"{name}: pointer=({screen.X},{screen.Y}), popup=({origin.X},{origin.Y}), window=({window.Position.X},{window.Position.Y}), anchor=({anchor.X},{anchor.Y}), size={bounds}, menu={menu.Bounds}, scale={popup.RenderScaling}");
                        Assert.True(origin.X >= work.X - 3 && origin.X + pixelWidth <= work.Right + 3);
                        if (pixelHeight <= work.Height) Assert.True(origin.Y >= work.Y - 3 && origin.Y + pixelHeight <= work.Bottom + 3);
                    }
                    measurements.Add(new { name, pointerX = screen.X, pointerY = screen.Y, originX = origin.X, originY = origin.Y, width = bounds.Width, height = bounds.Height, anchor.X, anchor.Y });
                    ViewerUi.SavePopupOf(menu, name); menu.Close(); await ViewerUi.Settle();
                }
                await Check(host, new Point(24, 24), "context-pointer-top-left");
                await Check(host, new Point(host.Bounds.Width / 2, host.Bounds.Height / 2), "context-pointer-image-centre");
                await Check(host, new Point(host.Bounds.Width - 24, 60), "context-pointer-right-margin");
                await Check(host, new Point(100, host.Bounds.Height - 32), "context-pointer-bottom-margin");
                // Nested text/border source after a failed open must retain its exact pointer anchor.
                await ViewerUi.Open(window, ViewerUi.Fixture("does-not-exist.jpg")); await ViewerUi.Settle();
                var banner = ViewerUi.Control<TextBlock>(window, "StatusText");
                await Check(banner, new Point(banner.Bounds.Width / 2, banner.Bounds.Height / 2), "context-pointer-status-text");
                ViewerUi.RightClick(host, new Point(32, 80)); await ViewerUi.Settle();
                var reopenedAt = new Point(host.Bounds.Width - 32, 60);
                ViewerUi.RightClick(host, reopenedAt); await ViewerUi.Settle();
                Assert.True(menu.IsOpen);
                var reopenedExpected = host.TranslatePoint(reopenedAt, window)!.Value;
                Assert.InRange(Math.Abs(menu.PlacementRect!.Value.X - reopenedExpected.X), 0, 0.5);
                Assert.InRange(Math.Abs(menu.PlacementRect!.Value.Y - reopenedExpected.Y), 0, 0.5);
                menu.Close(); await ViewerUi.Settle();
                host.RaiseEvent(new ContextRequestedEventArgs()); await ViewerUi.Settle(); Assert.True(menu.IsOpen); Assert.Null(menu.PlacementRect); menu.Close();
                var ids = menu.Items.OfType<MenuItem>().Select(i => i.Tag?.ToString()).ToArray();
                Assert.DoesNotContain("file.open", ids); Assert.DoesNotContain("file.saveAs", ids); Assert.DoesNotContain("file.reload", ids); Assert.DoesNotContain("file.delete", ids);
                Assert.Contains("panel.metadata", ids);
                ViewerUi.RightClick(host, new Point(60, 60)); await ViewerUi.Settle(); ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ContextMetadataMenu")); await ViewerUi.Settle();
                Assert.True(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                ViewerUi.RightClick(host, new Point(80, 40)); await ViewerUi.Settle(); Assert.True(ViewerUi.Control<MenuItem>(window, "ContextMetadataMenu").IsChecked); menu.Close();
                var directory = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
                if (!string.IsNullOrWhiteSpace(directory)) File.WriteAllText(Path.Combine(directory, "context-pointer-positions.json"), JsonSerializer.Serialize(measurements, new JsonSerializerOptions { WriteIndented = true }));
            }
            finally { window.Close(); }
            return 0;
        });
}
