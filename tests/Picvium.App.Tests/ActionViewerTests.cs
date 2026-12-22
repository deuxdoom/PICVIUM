using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Picvium.Core.Viewing;

namespace Picvium.App.Tests;

public sealed class ActionViewerTests
{
    [Fact]
    public Task ImplementedControlsHaveStableIdsAndAllZoomSurfacesUseTheSameAction()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                var registry = window.Actions;
                Assert.True(registry.Actions.ContainsKey("ai.upscale")); // T5A-03
                Assert.True(registry.Actions.ContainsKey("batch.convert")); // T6-01
                Assert.True(registry.Actions.ContainsKey("app.settings"));
                Assert.False(registry.CanExecute("file.saveAs"));
                Assert.False(await registry.ExecuteAsync("removed.oldAction"));
                foreach (var item in ViewerUi.Control<Menu>(window, "MainMenu").GetLogicalDescendants().OfType<MenuItem>().Where(m => m.Items.Count == 0))
                    Assert.True(item.Tag is string id && registry.Actions.ContainsKey(id), $"Unregistered menu: {item.Name}");
                foreach (var name in new[] { "ZoomInMenu", "ZoomInButton", "ContextZoomInMenu" })
                    Assert.Equal("view.zoomIn", ViewerUi.Control<Control>(window, name).Tag);
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                await ViewerUi.Settle();
                Assert.True(registry.CanExecute("view.zoomIn"));
                var notifications = 0;
                registry.StateChanged += (_, _) => notifications++;
                ViewerUi.Click(ViewerUi.Control<Button>(window, "ZoomInButton"));
                ViewerUi.Key(window, Key.Add);
                await ViewerUi.Settle();
                ViewerUi.RightClick(ViewerUi.Control<Border>(window, "ViewerHost"));
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ContextZoomInMenu"));
                Assert.Equal(6, notifications); // three routes enter/leave the registry, with no duplicate hotkey execution
                Assert.Equal(ImageInfoText.Zoom(ViewZoom.In(ViewZoom.In(ViewZoom.In(1)))), ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text);
                Assert.False(ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu").IsOpen);
                ViewerUi.SaveFrame(window, "actions-shared-zoom");
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task CommandSearchFindsRunsAndSkipsUnavailableCommandsThroughTheRegistry()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                await ViewerUi.Settle();
                var zoom = ViewerUi.Control<TextBlock>(window, "ZoomInfo");
                var before = zoom.Text;
                ViewerUi.Key(window, Avalonia.Input.Key.P, Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift);
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await ViewerUi.Settle();
                var palette = window.OwnedWindows[0];
                Assert.Equal("명령 검색", palette.Title);
                var search = palette.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearch");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "PaletteResults");
                var all = results.ItemsSource!.Cast<Picvium.Core.Commands.CommandEntry>().ToArray();
                Assert.DoesNotContain(all, c => c.Id == "app.commandPalette");
                foreach (var retired in new[] { "edit.undo", "edit.redo", "edit.cropApply", "edit.cropCancel" })
                    Assert.DoesNotContain(all, c => c.Id == retired);
                Assert.Contains(all, c => c.Id == "view.zoomIn" && c.Path == "보기" && c.Shortcut == "+");
                search.Text = "ㅎㄷ";
                await ViewerUi.Settle();
                Assert.Equal("view.zoomIn", ((Picvium.Core.Commands.CommandEntry)results.SelectedItem!).Id);
                search.Text = "실행 취소";
                await ViewerUi.Settle();
                var undo = Assert.IsType<Picvium.Core.Commands.CommandEntry>(Assert.Single(results.Items));
                Assert.Equal("quick.undo", undo.Id);
                Assert.False(undo.Enabled);
                palette.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
                await ViewerUi.Settle();
                Assert.Single(window.OwnedWindows); // inactive quick undo cannot run or close the search
                search.Text = "zzzz no such command";
                await ViewerUi.Settle();
                Assert.True(palette.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PaletteEmpty").IsVisible);
                search.Text = "확대";
                await ViewerUi.Settle();
                ViewerUi.SaveFrame(palette, "command-palette");
                palette.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                await ViewerUi.Until(() => zoom.Text != before);
                Assert.Equal(ImageInfoText.Zoom(ViewZoom.In(1)), zoom.Text);
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
            }
            return 0;
        });
}
