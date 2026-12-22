using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Picvium.App.Tests;

public sealed class MenuLayoutTests
{
    [Theory]
    [InlineData(1200, 800, 14)]
    [InlineData(1200, 800, 18)]
    [InlineData(640, 400, 14)]
    public Task ContextMenuKeepsEveryShortcutWithinItsRowAndPopup(int width, int height, int fontSize)
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(width, height);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var menu = ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu");
                menu.FontSize = fontSize;
                if (ViewerUi.NativeDesktop && width == 640 && window.Screens.Primary is { } screen)
                {
                    // Exercise screen-edge flip/slide as well as the minimum-size viewer.
                    window.Position = new PixelPoint(screen.WorkingArea.Right - (int)(width * window.RenderScaling),
                        screen.WorkingArea.Bottom - (int)(height * window.RenderScaling));
                }
                await ViewerUi.Settle();
                ViewerUi.RightClick(host);
                await ViewerUi.Settle();
                Assert.NotNull(menu.PlacementRect);
                VerifyShortcuts(menu, $"context-menu-{width}-{fontSize}");
                menu.Close();

                // A new request gets its own anchor; keyboard requests keep the normal Bottom placement.
                await ViewerUi.Settle();
                host.RaiseEvent(new ContextRequestedEventArgs());
                await ViewerUi.Settle();
                Assert.Null(menu.PlacementRect);
                VerifyShortcuts(menu, $"context-menu-keyboard-{width}-{fontSize}");
                menu.Close();

                // No cached width: a reopened menu still fits after its text metrics change.
                menu.FontSize = fontSize + 2;
                await ViewerUi.Settle();
                ViewerUi.RightClick(host);
                await ViewerUi.Settle();
                VerifyShortcuts(menu, $"context-menu-reopen-{width}-{fontSize}");
                menu.Close();
            }
            finally { window.Close(); }
            return 0;
        });

    private static void VerifyShortcuts(ContextMenu menu, string name)
    {
        Assert.True(menu.IsOpen);
        var rows = menu.GetVisualDescendants().OfType<MenuItem>()
            .Where(item => item.IsVisible)
            .Select(item => (Item: item, Gesture: item.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(t => t.Name == "PART_InputGestureText")))
            .Where(row => row.Gesture is { IsVisible: true } && !string.IsNullOrEmpty(row.Gesture.Text))
            .Select(row => new
            {
                row.Item.Name, Header = row.Item.Header?.ToString(), Shortcut = row.Gesture!.Text,
                RowWidth = row.Item.Bounds.Width, RowDesiredWidth = row.Item.DesiredSize.Width,
                ShortcutLeft = row.Gesture.TranslatePoint(default, menu)!.Value.X,
                ShortcutRight = row.Gesture.TranslatePoint(new Point(row.Gesture.Bounds.Width, 0), menu)!.Value.X,
                ShortcutRightInRow = row.Gesture.TranslatePoint(new Point(row.Gesture.Bounds.Width, 0), row.Item)!.Value.X,
            }).ToArray();
        Assert.Contains(rows, row => row.Name == "ContextMetadataMenu" && row.Shortcut == "Ctrl+I");
        ViewerUi.SavePopupOf(menu, name);
        var directory = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(new
            {
                Backend = ViewerUi.NativeDesktop ? "Windows desktop" : "headless",
                RenderScaling = TopLevel.GetTopLevel(menu)!.RenderScaling,
                menu.FontSize, Width = menu.Bounds.Width, DesiredWidth = menu.DesiredSize.Width,
                menu.MinWidth, menu.MaxWidth, menu.Placement,
                Anchor = menu.PlacementRect is { } anchor ? new { anchor.X, anchor.Y } : null, Rows = rows,
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        foreach (var row in rows)
        {
            Assert.True(row.ShortcutLeft >= 0 && row.ShortcutRight <= menu.Bounds.Width + 0.5,
                $"{row.Name}: {row.Shortcut} ends at {row.ShortcutRight:0.##}, menu width {menu.Bounds.Width:0.##}.");
            Assert.True(row.ShortcutRightInRow <= row.RowWidth + 0.5,
                $"{row.Name}: {row.Shortcut} extends beyond its row.");
        }
    }
}
