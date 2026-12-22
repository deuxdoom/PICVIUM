using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Picvium.App.Tests;

public sealed class UiPolishTests
{
    private static T Find<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Theory]
    [InlineData(1200, 800)]
    [InlineData(640, 600)]
    public Task SidebarCloseAndSectionMetricsStayAlignedAtBothWindowWidths(int width, int height)
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(width, height);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("metadata-independent.jpg"));
                await window.Actions.ExecuteAsync("panel.metadata"); await ViewerUi.Settle();
                var close = Find<Button>(window, "MetadataClose"); var icon = Find<Avalonia.Controls.Shapes.Path>(window, "MetadataCloseIcon");
                Assert.Equal(32, close.Bounds.Width); Assert.Equal(32, close.Bounds.Height);
                Assert.Equal(HorizontalAlignment.Center, close.HorizontalContentAlignment);
                Assert.Equal(VerticalAlignment.Center, close.VerticalContentAlignment);
                var center = icon.TranslatePoint(new Point(10, 10), close)!.Value;
                Assert.InRange(Math.Abs(center.X - close.Bounds.Width / 2), 0, 1);
                Assert.InRange(Math.Abs(center.Y - close.Bounds.Height / 2), 0, 1);
                Assert.Equal(1.5, icon.StrokeThickness);
                var section = Find<Expander>(window, "MetadataCamera");
                Assert.Equal(36, section.MinHeight); Assert.Equal(new Thickness(12), section.Padding);
                var search = Find<TextBox>(window, "MetadataSearch"); Assert.Equal(32, search.MinHeight);
                ViewerUi.SaveFrame(window, $"polish-sidebar-{width}");
                ViewerUi.Click(close); await ViewerUi.Settle(); Assert.False(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task SharedDialogButtonsUseConsistentTargetsAndContentAlignment()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                var customize = window.Actions.ExecuteAsync("app.customizeToolbar");
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1); await ViewerUi.Settle();
                var dialog = window.OwnedWindows[0];
                foreach (var button in dialog.GetVisualDescendants().OfType<Button>().Where(b => b is not CheckBox && b.Name?.StartsWith("Toolbar") == true))
                {
                    Assert.Equal(32, button.MinHeight); Assert.Equal(13, button.FontSize);
                    Assert.Equal(HorizontalAlignment.Center, button.HorizontalContentAlignment);
                    Assert.Equal(VerticalAlignment.Center, button.VerticalContentAlignment);
                }
                Assert.Contains("primary", Find<Button>(dialog, "ToolbarApply").Classes);
                ViewerUi.SaveFrame(dialog, "polish-toolbar-dialog"); ViewerUi.Click(Find<Button>(dialog, "ToolbarCancel")); await customize;
                var settings = window.Actions.ExecuteAsync("app.settings");
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1); await ViewerUi.Settle(); dialog = window.OwnedWindows[0];
                Assert.Contains("primary", Find<Button>(dialog, "SettingsApply").Classes);
                Assert.Equal(HorizontalAlignment.Left, Find<Button>(dialog, "SettingsReset").HorizontalAlignment);
                ViewerUi.SaveFrame(dialog, "polish-settings-dialog"); ViewerUi.Click(Find<Button>(dialog, "SettingsCancel")); await settings;
            }
            finally { foreach (var owned in window.OwnedWindows.ToArray()) owned.Close(); window.Close(); }
            return 0;
        });
}
