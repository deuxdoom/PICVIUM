using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Platform;
using Picvium.Core.Commands;
using Picvium.Core.Settings;
using Picvium.App.Localization;

namespace Picvium.App.Tests;

public sealed class ToolbarViewerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static T Find<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
    private static string[] VisibleIds(Picvium.App.MainWindow window) => ViewerUi.Control<StackPanel>(window, "ToolbarItems").Children
        .OfType<Border>().Where(b => b.IsVisible && b.Child?.Tag is string).Select(b => (string)b.Child!.Tag!).ToArray();
    private static async Task<Window> Customize(Picvium.App.MainWindow window)
    {
        await ViewerUi.Settle(); ViewerUi.Click(ViewerUi.Control<Button>(window, "ToolbarCustomizeButton"));
        await ViewerUi.Until(() => window.OwnedWindows.Count == 1); await ViewerUi.Settle(); return window.OwnedWindows[0];
    }

    [Fact]
    public Task RetiredViewerEditingIdsStaySavedWithoutAppearingInToolbarOrCommandSearch()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-retired-toolbar-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            string[] retired = ["edit.undo", "edit.redo", "edit.cropApply", "edit.cropCancel"];
            string[] ids = ["file.open", .. retired, ToolbarLayout.Separator, "edit.crop", "edit.resize", "edit.rotateCw", "view.zoomIn"];
            using (var store = new SettingsStore(paths))
            {
                var initial = await store.LoadAsync(Token);
                await store.SaveAsync(initial.Settings with { Toolbar = initial.Settings.Toolbar with { CommandIds = ids } }, Token);
            }
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await window.InitializePreferencesAsync(paths);
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                await ViewerUi.Settle();
                Assert.Equal(ids, ViewerUi.Field<PicviumSettings>(window, "_preferences").Toolbar.CommandIds);
                Assert.Equal(new[] { "file.open", "edit.crop", "edit.resize", "edit.rotateCw", "view.zoomIn" }, VisibleIds(window));
                foreach (var id in retired)
                {
                    Assert.False(window.Actions.Actions.ContainsKey(id));
                    Assert.False(await window.Actions.ExecuteAsync(id));
                }
                foreach (var id in new[] { "edit.mode", "edit.crop", "edit.resize", "edit.rotateCw", "edit.rotateCcw", "edit.flipHorizontal", "edit.flipVertical" })
                    Assert.True(window.Actions.CanExecute(id));
                await window.Actions.ExecuteAsync("view.smooth"); // exercise an ordinary settings save
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                using var saved = new SettingsStore(paths);
                Assert.Equal(ids, (await saved.LoadAsync(Token)).Settings.Toolbar.CommandIds);
            }
            finally { window.Close(); Directory.Delete(folder, recursive: true); }
            return 0;
        });

    [Fact]
    public Task DefaultToolbarPlacesThumbnailsAfterExifAndLeavesEditingAndMediaOptional()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-toolbar-default-").FullName;
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await window.InitializePreferencesAsync(ViewerUi.UserPaths(folder));
                await window.IconThemeLoading!;
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                await ViewerUi.Settle();
                var ids = VisibleIds(window);
                Assert.Equal("view.thumbnails", ids[Array.IndexOf(ids, "panel.metadata") + 1]);
                foreach (var id in new[] { "edit.crop", "edit.resize", "ai.upscale", "view.playPause", "view.previousPage", "view.nextPage" })
                    Assert.DoesNotContain(id, ViewerUi.Field<PicviumSettings>(window, "_preferences").Toolbar.CommandIds);
                ViewerUi.Click(Find<Button>(window, "ThumbnailsButton"));
                await ViewerUi.Settle();
                Assert.True(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                ViewerUi.SaveFrame(window, "toolbar-default-thumbnails");
                var dialog = await Customize(window);
                var available = Find<ListBox>(dialog, "ToolbarAvailable").Items.Cast<string>().ToArray();
                Assert.Contains("edit.crop", available); Assert.Contains("edit.resize", available);
                if (OperatingSystem.IsWindows()) Assert.Contains("ai.upscale", available);
                ViewerUi.Click(Find<Button>(dialog, "ToolbarReset"));
                Assert.Equal(ToolbarLayout.DefaultIds, Find<ListBox>(dialog, "ToolbarChosen").Items.Cast<string>());
                ViewerUi.Click(Find<Button>(dialog, "ToolbarCancel"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); Directory.Delete(folder, true); }
            return 0;
        });

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("ja")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("ru")]
    public Task ThumbnailsCanBeAddedToggledAndRestoredWithLocalizedOverflow(string language)
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-toolbar-thumbnails-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            var imagePath = Path.Combine(folder, "image.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), imagePath);
            string[] original = ["file.open", "file.saveAs", "edit.resize", "edit.crop", "view.zoomIn", "view.zoomOut", "view.fit", "view.actualSize", "panel.metadata"];
            using (var seed = new SettingsStore(paths))
            {
                await seed.LoadAsync(Token);
                await seed.SaveAsync(new() { Toolbar = new() { CommandIds = original } }, Token);
            }
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                await window.IconThemeLoading!;
                await LanguageService.ApplyAsync(language);
                await ViewerUi.Open(window, imagePath);
                Assert.DoesNotContain("view.thumbnails", VisibleIds(window));
                var dialog = await Customize(window);
                Find<TextBox>(dialog, "ToolbarSearch").Text = window.Actions.Actions["view.thumbnails"].DisplayName();
                await ViewerUi.Settle();
                var available = Find<ListBox>(dialog, "ToolbarAvailable");
                Assert.Equal("view.thumbnails", Assert.Single(available.Items.Cast<string>()));
                available.SelectedItem = "view.thumbnails";
                Assert.Contains(available.GetVisualDescendants().OfType<Image>(), i => i.Source is Bitmap && i.Bounds.Width == 20);
                var caption = available.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.Text == window.Actions.Actions["view.thumbnails"].DisplayName());
                Assert.True(caption.TranslatePoint(new Point(caption.Bounds.Width, 0), available)!.Value.X <= available.Bounds.Width + 0.5);
                ViewerUi.SaveFrame(dialog, "thumbnails-customize-" + language);
                ViewerUi.Click(Find<Button>(dialog, "ToolbarAdd"));
                ViewerUi.Click(Find<Button>(dialog, "ToolbarApply"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0 && window.Actions.CanExecute("app.customizeToolbar"));
                await ViewerUi.Settle();
                Assert.Equal(original.Append("view.thumbnails"), VisibleIds(window));
                var button = Find<Button>(window, "ThumbnailsButton");
                Assert.Equal(window.Actions.Actions["view.thumbnails"].DisplayName(), Avalonia.Automation.AutomationProperties.GetName(button));
                Assert.Contains("Ctrl+Shift+F", Avalonia.Automation.AutomationProperties.GetName((Control)ToolTip.GetTip(button)!));
                var strip = ViewerUi.Control<Border>(window, "ThumbnailStrip");
                var menuItem = ViewerUi.Control<MenuItem>(window, "ThumbnailsMenu");
                ViewerUi.Click(button); await ViewerUi.Settle(); Assert.True(strip.IsVisible); Assert.True(menuItem.IsChecked);
                ViewerUi.Key(window, Key.F, KeyModifiers.Control | KeyModifiers.Shift);
                await ViewerUi.Settle(); Assert.False(strip.IsVisible); Assert.False(menuItem.IsChecked);
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ViewMenu")); await ViewerUi.Settle();
                ViewerUi.Click(menuItem); await ViewerUi.Settle(); Assert.True(strip.IsVisible);
                ViewerUi.SaveFrame(window, "thumbnails-toolbar-" + language);

                dialog = await Customize(window);
                Find<CheckBox>(dialog, "ToolbarLabels").IsChecked = true;
                ViewerUi.Click(Find<Button>(dialog, "ToolbarApply"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0 && window.Actions.CanExecute("app.customizeToolbar"));
                window.Width = 640; await ViewerUi.Settle();
                var overflow = ViewerUi.Control<Button>(window, "ToolbarOverflowButton");
                Assert.True(overflow.IsVisible); Assert.DoesNotContain("view.thumbnails", VisibleIds(window));
                ViewerUi.Click(overflow); await ViewerUi.Settle();
                var popup = overflow.ContextMenu!;
                var item = popup.Items.OfType<MenuItem>().Single(i => (string?)i.Tag == "view.thumbnails");
                Assert.Equal(window.Actions.Actions["view.thumbnails"].DisplayName(), item.Header);
                Assert.True(item.IsChecked); Assert.True(item.IsEnabled);
                var header = item.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_HeaderPresenter");
                Assert.True(header.DesiredSize.Width <= header.Bounds.Width + 0.5);
                var popupRoot = TopLevel.GetTopLevel(item)!;
                Assert.True(item.TranslatePoint(new Point(item.Bounds.Width, 0), popupRoot)!.Value.X <= popupRoot.ClientSize.Width + 0.5);
                ViewerUi.SavePopupOf(popup, "thumbnails-overflow-" + language);
                ViewerUi.Click(item); await ViewerUi.Settle(); Assert.False(strip.IsVisible); Assert.False(menuItem.IsChecked);
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                window = ViewerUi.Show(); await window.InitializePreferencesAsync(paths);
                await window.IconThemeLoading!;
                window.Width = 2200; // Preferences restore the saved 640 DIP window before it is widened.
                await ViewerUi.Open(window, imagePath); await ViewerUi.Settle();
                ViewerUi.SaveFrame(window, "thumbnails-restart-" + language);
                Assert.True(VisibleIds(window).Contains("view.thumbnails"), $"width={window.Width}, bounds={window.Bounds}; saved={string.Join(',', ViewerUi.Field<PicviumSettings>(window, "_preferences").Toolbar.CommandIds)}; visible={string.Join(',', VisibleIds(window))}");
                Assert.False(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                using var saved = new SettingsStore(paths);
                var settings = (await saved.LoadAsync(Token)).Settings;
                Assert.Equal(original.Append("view.thumbnails"), settings.Toolbar.CommandIds);
                Assert.True(settings.Toolbar.ShowLabels);
                Assert.False(settings.Appearance.ShowThumbnails);
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                await LanguageService.ApplyAsync("ko");
                Directory.Delete(folder, true);
            }
            return 0;
        });

    [Fact]
    public Task HideReorderSeparatorApplyCancelAndRestartKeepMenusAndKeysWorking()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-toolbar-ui-").FullName;
            var paths = ViewerUi.UserPaths(folder); var window = ViewerUi.Show();
            try
            {
                using (var seed = new SettingsStore(paths))
                {
                    await seed.LoadAsync(Token);
                    await seed.SaveAsync(new() { Toolbar = new() { CommandIds = ToolbarLayout.DefaultIdsV8 } }, Token);
                }
                await window.InitializePreferencesAsync(paths); await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                var dialog = await Customize(window);
                var chosen = Find<ListBox>(dialog, "ToolbarChosen"); chosen.SelectedItem = "edit.crop";
                ViewerUi.Click(Find<Button>(dialog, "ToolbarRemove"));
                chosen.SelectedItem = "edit.resize";
                while (chosen.SelectedIndex > 0) ViewerUi.Click(Find<Button>(dialog, "ToolbarUp"));
                ViewerUi.Click(Find<Button>(dialog, "ToolbarSeparator"));
                ViewerUi.SaveFrame(dialog, "toolbar-customization");
                ViewerUi.Click(Find<Button>(dialog, "ToolbarApply"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0 && window.Actions.CanExecute("app.customizeToolbar")); await ViewerUi.Settle();
                Assert.Equal("edit.resize", VisibleIds(window)[0]); Assert.DoesNotContain("edit.crop", VisibleIds(window));
                ViewerUi.Key(window, Key.X);
                await ViewerUi.Until(() => window.OwnedWindows.OfType<EditorWindow>().Any());
                var editor = window.OwnedWindows.OfType<EditorWindow>().Single();
                await ViewerUi.Until(() => EditorWindowTests.Find<Button>(editor, "EditorSaveButton").IsEnabled);
                Assert.True(EditorWindowTests.Find<Canvas>(editor, "EditorCropOverlay").IsVisible);
                ViewerUi.Key(editor, Key.Escape); await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                dialog = await Customize(window); Find<ListBox>(dialog, "ToolbarChosen").SelectedItem = "file.open";
                ViewerUi.Click(Find<Button>(dialog, "ToolbarUp")); ViewerUi.Click(Find<Button>(dialog, "ToolbarCancel"));
                await ViewerUi.Settle(); Assert.Equal("edit.resize", VisibleIds(window)[0]);
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                window = ViewerUi.Show(); await window.InitializePreferencesAsync(paths); await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp")); await ViewerUi.Settle();
                Assert.Equal("edit.resize", VisibleIds(window)[0]); Assert.DoesNotContain("edit.crop", VisibleIds(window));
                Assert.True(ViewerUi.Control<MenuItem>(window, "CropMenu").IsEnabled);
                ViewerUi.SaveFrame(window, "toolbar-reordered-restart");
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); Directory.Delete(folder, true); }
            return 0;
        });

    [Fact]
    public Task LabelledNarrowToolbarOverflowUsesSharedExecutionAndCheckedState()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-toolbar-overflow-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            using (var seed = new SettingsStore(paths))
            {
                await seed.LoadAsync(Token); await seed.SaveAsync(new() { Toolbar = new() { ShowLabels = true, CommandIds =
                    ["file.open", "file.openFolder", "file.saveAs", "edit.resize", "app.settings", "view.actualSize", "view.fullScreen", "separator", "edit.crop", "view.zoomIn", "view.zoomOut", "view.smooth", "panel.metadata"] } }, Token);
            }
            var window = ViewerUi.Show(640, 600);
            try
            {
                await window.InitializePreferencesAsync(paths); await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp")); await ViewerUi.Settle();
                var overflow = ViewerUi.Control<Button>(window, "ToolbarOverflowButton"); Assert.True(overflow.IsVisible);
                var items = ViewerUi.Control<StackPanel>(window, "ToolbarItems");
                foreach (var child in items.Children.Where(c => c.IsVisible))
                    Assert.True(child.TranslatePoint(new Point(child.Bounds.Width, 0), window)!.Value.X <= overflow.TranslatePoint(new Point(), window)!.Value.X + 1);
                ViewerUi.SaveFrame(window, "toolbar-overflow-labels-640");
                ViewerUi.Click(overflow); await ViewerUi.Settle();
                var menu = Assert.IsType<ContextMenu>(overflow.ContextMenu);
                Assert.True(menu.IsOpen);
                Assert.True(menu.Items.OfType<MenuItem>().Any(i => (string?)i.Tag == "view.zoomIn"), $"visible={string.Join(',', VisibleIds(window))}; overflow={string.Join(',', menu.Items.OfType<MenuItem>().Select(i => i.Tag))}; widths={string.Join(',', items.Children.OfType<Border>().Select(b => b.Child?.Tag?.ToString() + '=' + b.DesiredSize.Width))}");
                var zoom = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Tag == "view.zoomIn"); Assert.True(zoom.IsEnabled);
                ViewerUi.SavePopupOf(menu, "toolbar-overflow-menu");
                ViewerUi.Click(zoom); await ViewerUi.Settle(); Assert.Equal("125%", ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text);
                Assert.False(menu.IsOpen);
                ViewerUi.Click(overflow); await ViewerUi.Settle(); var smooth = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Tag == "view.smooth");
                Assert.False(smooth.IsChecked); ViewerUi.Click(smooth); await ViewerUi.Settle();
                ViewerUi.Click(overflow); await ViewerUi.Settle(); smooth = menu.Items.OfType<MenuItem>().Single(i => (string?)i.Tag == "view.smooth"); Assert.True(smooth.IsChecked);
                Assert.Equal(BitmapInterpolationMode.HighQuality, RenderOptions.GetBitmapInterpolationMode(ViewerUi.Control<Image>(window, "Viewer")));
                menu.Close(); window.Width = 1800; await ViewerUi.Settle();
                Assert.False(overflow.IsVisible); Assert.Equal(12, VisibleIds(window).Length);
                Assert.Contains("Ctrl+R", Avalonia.Automation.AutomationProperties.GetName((Control)ToolTip.GetTip(ViewerUi.Control<Button>(window, "ResizeButton"))!));
                Assert.Contains("(-)", Avalonia.Automation.AutomationProperties.GetName((Control)ToolTip.GetTip(ViewerUi.Control<Button>(window, "ZoomOutButton"))!));
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); Directory.Delete(folder, true); }
            return 0;
        });

    [Fact]
    public Task EmptyAndUnknownToolbarCanBeRecoveredWithoutResettingOtherCategories()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-toolbar-recovery-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            using (var seed = new SettingsStore(paths))
            {
                await seed.LoadAsync(Token); await seed.SaveAsync(new() { Metadata = new() { ShowSidebar = true }, Viewer = new() { Smooth = true }, Export = new() { JpegQuality = 74 }, Toolbar = new() { CommandIds = ["old.removed"] } }, Token);
            }
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths); await ViewerUi.Settle(); Assert.Empty(VisibleIds(window));
                Assert.False(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                await window.Actions.ExecuteAsync("panel.metadata"); // toolbar reset preserves this session choice
                Assert.True(ViewerUi.Control<Button>(window, "ToolbarCustomizeButton").IsVisible);
                var dialog = await Customize(window);
                Find<TextBox>(dialog, "ToolbarSearch").Text = window.Actions.Actions["file.openFolder"].DisplayName(); await ViewerUi.Settle();
                Assert.Equal("file.openFolder", Assert.Single(Find<ListBox>(dialog, "ToolbarAvailable").Items.Cast<string>()));
                Assert.DoesNotContain("ai.upscale", Find<ListBox>(dialog, "ToolbarAvailable").Items.Cast<string>());
                Find<ListBox>(dialog, "ToolbarChosen").SelectedItem = "old.removed";
                ViewerUi.Click(Find<Button>(dialog, "ToolbarRemove")); ViewerUi.Click(Find<Button>(dialog, "ToolbarApply"));
                await ViewerUi.Until(() => window.Actions.CanExecute("app.customizeToolbar")); await ViewerUi.Settle(); Assert.Empty(VisibleIds(window));
                dialog = await Customize(window); ViewerUi.Click(Find<Button>(dialog, "ToolbarReset")); ViewerUi.Click(Find<Button>(dialog, "ToolbarApply"));
                await ViewerUi.Until(() => window.Actions.CanExecute("app.customizeToolbar")); await ViewerUi.Settle();
                Assert.Contains("file.open", VisibleIds(window)); Assert.True(ViewerUi.Control<Border>(window, "MetadataHost").IsVisible);
                Assert.True(ViewerUi.Control<CheckBox>(window, "SmoothCheck").IsChecked);
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                using var reloaded = new SettingsStore(paths); var current = (await reloaded.LoadAsync(Token)).Settings;
                Assert.Equal(ToolbarLayout.DefaultIds, current.Toolbar.CommandIds); Assert.Equal(74, current.Export.JpegQuality); Assert.True(current.Metadata.ShowSidebar); Assert.True(current.Viewer.Smooth);
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); Directory.Delete(folder, true); }
            return 0;
        });
}
