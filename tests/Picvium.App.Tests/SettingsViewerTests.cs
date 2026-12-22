using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Platform;
using Picvium.Core.Settings;
using Picvium.App.Localization;

namespace Picvium.App.Tests;

public sealed class SettingsViewerTests
{
    [Fact(Explicit = true)]
    public Task FinalNineLanguagePreferencesRemainReadableWithoutSessionPanelSettings()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-final-preferences-").FullName;
            var window = ViewerUi.Show(640, 600);
            try
            {
                await window.InitializePreferencesAsync(ViewerUi.UserPaths(folder));
                var languages = Environment.GetEnvironmentVariable("PICVIUM_VERIFY_LANGUAGES")?.Split(',')
                    ?? ["ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru"];
                foreach (var language in languages)
                {
                    await LanguageService.ApplyAsync(language);
                    var opening = window.Actions.ExecuteAsync("app.settings");
                    var dialog = await Dialog(window);
                    dialog.Width = 440;
                    if (ViewerUi.NativeDesktop) await Task.Delay(250, TestContext.Current.CancellationToken);
                    var boxes = dialog.GetVisualDescendants().OfType<CheckBox>().ToArray();
                    Assert.DoesNotContain(boxes, box => box.Name is "SettingsThumbnails" or "SettingsMetadata");
                    foreach (var box in boxes)
                        Assert.True(box.DesiredSize.Width <= box.Bounds.Width + box.Margin.Left + box.Margin.Right + 1);
                    var scroll = dialog.GetVisualDescendants().OfType<ScrollViewer>().First();
                    Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
                    for (var offset = 0.0; offset < scroll.Extent.Height; offset += Math.Max(200, scroll.Viewport.Height - 30))
                    {
                        scroll.Offset = new Avalonia.Vector(0, offset);
                        await ViewerUi.Settle();
                        ViewerUi.SaveFrame(dialog, $"preferences-p1-{language}-{offset:0}");
                        Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
                    }
                    ViewerUi.Click(Find<Button>(dialog, "SettingsCancel"));
                    await opening;
                }
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); Directory.Delete(folder, true); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });

    private static T Find<T>(Window window, string name) where T : Control
        => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
    private static async Task<Window> Dialog(Picvium.App.MainWindow window)
    {
        await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
        await ViewerUi.Settle();
        return window.OwnedWindows[0];
    }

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
    public Task CheckedThumbnailsReserveNoSpaceUntilAnImageIsLoaded(string language)
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-empty-thumbnails-").FullName;
            var image = Path.Combine(folder, "image.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), image);
            var broken = Path.Combine(folder, "broken.png");
            File.WriteAllBytes(broken, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(ViewerUi.UserPaths(folder));
                await LanguageService.ApplyAsync(language);
                var strip = ViewerUi.Control<Border>(window, "ThumbnailStrip");
                var menu = ViewerUi.Control<MenuItem>(window, "ThumbnailsMenu");
                var list = ViewerUi.Control<ListBox>(window, "ThumbnailList");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var decodes = MainWindow.ThumbnailDecodes;
                foreach (var width in new[] { 1200, 640 })
                {
                    window.Width = width;
                    await ViewerUi.Settle();
                    var emptyHeight = host.Bounds.Height;
                    await window.Actions.ExecuteAsync("view.thumbnails");
                    await ViewerUi.Settle();
                    Assert.True(menu.IsChecked);
                    Assert.False(strip.IsVisible);
                    Assert.Equal(emptyHeight, host.Bounds.Height);
                    Assert.Null(list.ItemsSource);
                    ViewerUi.SaveFrame(window, $"thumbnails-empty-{language}-{width}");
                    await window.Actions.ExecuteAsync("view.thumbnails");
                }
                await window.Actions.ExecuteAsync("view.thumbnails");
                await ViewerUi.Open(window, broken);
                Assert.True(menu.IsChecked);
                Assert.False(strip.IsVisible);
                Assert.Null(list.ItemsSource);
                Assert.Equal(decodes, MainWindow.ThumbnailDecodes);
                await ViewerUi.Open(window, image);
                await ViewerUi.Until(() => strip.IsVisible && list.ItemsSource is not null);
                Assert.True(menu.IsChecked);
                ViewerUi.Key(window, Key.F);
                await ViewerUi.Settle();
                Assert.False(strip.IsVisible);
                ViewerUi.Key(window, Key.F);
                await ViewerUi.Settle();
                Assert.True(strip.IsVisible);
                ViewerUi.Key(window, Key.F, KeyModifiers.Control | KeyModifiers.Shift);
                await ViewerUi.Settle();
                Assert.False(strip.IsVisible);
                Assert.False(menu.IsChecked);
            }
            finally
            {
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                Directory.Delete(folder, true);
            }
            return 0;
        });

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public Task EveryLaunchStartsWithThumbnailsHiddenRegardlessOfSavedState(bool? savedVisible)
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-thumbnail-startup-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            var image = Path.Combine(folder, "image.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), image);
            var expected = new PicviumSettings();
            if (savedVisible is { } visible)
            {
                expected = expected with
                {
                    Appearance = expected.Appearance with { ShowThumbnails = visible, Language = "en" },
                    Viewer = new() { Smooth = true },
                    Export = new() { JpegQuality = 74 },
                    Toolbar = new() { CommandIds = ["file.open", "view.thumbnails", "app.settings"] },
                    Updates = new() { CheckOnStartup = false },
                };
                using var seed = new SettingsStore(paths);
                await seed.LoadAsync(TestContext.Current.CancellationToken);
                await seed.SaveAsync(expected, TestContext.Current.CancellationToken);
            }
            var window = ViewerUi.Show();
            try
            {
                Assert.False(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                await window.InitializePreferencesAsync(paths);
                Assert.False(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                Assert.True(File.Exists(Path.Combine(paths.SettingsDirectory, "settings.ini")));
                var decodes = MainWindow.ThumbnailDecodes;
                await ViewerUi.Open(window, image);
                await ViewerUi.Settle();
                Assert.False(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                Assert.False(ViewerUi.Control<MenuItem>(window, "ThumbnailsMenu").IsChecked);
                Assert.Null(ViewerUi.Control<ListBox>(window, "ThumbnailList").ItemsSource);
                Assert.Equal(decodes, MainWindow.ThumbnailDecodes);
                var current = ViewerUi.Field<PicviumSettings>(window, "_preferences");
                Assert.False(current.Appearance.ShowThumbnails);
                Assert.Equal(expected.Viewer.Smooth, current.Viewer.Smooth);
                Assert.Equal(expected.Export.JpegQuality, current.Export.JpegQuality);
                Assert.Equal(expected.Toolbar.CommandIds, current.Toolbar.CommandIds);
                Assert.Equal(expected.Updates.CheckOnStartup, current.Updates.CheckOnStartup);

                ViewerUi.Key(window, Key.OemComma, KeyModifiers.Control);
                var dialog = await Dialog(window);
                Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<CheckBox>(), c => c.Name == "SettingsThumbnails");
                ViewerUi.Click(Find<Button>(dialog, "SettingsApply"));
                await ViewerUi.Until(() => window.Actions.CanExecute("app.settings"));
                Assert.False(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                await window.Actions.ExecuteAsync("view.thumbnails");
                await ViewerUi.Until(() => ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible && window.Actions.CanExecute("app.settings"));
                Assert.True(ViewerUi.Control<MenuItem>(window, "ThumbnailsMenu").IsChecked);
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                using (var stored = new SettingsStore(paths))
                    Assert.True((await stored.LoadAsync(TestContext.Current.CancellationToken)).Settings.Appearance.ShowThumbnails);

                window = ViewerUi.Show();
                await window.InitializePreferencesAsync(paths);
                await ViewerUi.Open(window, image);
                Assert.False(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                Assert.False(ViewerUi.Control<MenuItem>(window, "ThumbnailsMenu").IsChecked);
                ViewerUi.Key(window, Key.F, KeyModifiers.Control | KeyModifiers.Shift);
                await ViewerUi.Settle();
                Assert.True(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                Directory.Delete(folder, true);
            }
            return 0;
        });

    [Fact]
    public Task SettingsApplyCancelResetAndMenuTogglesSurviveRestart()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-ui-settings-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ToolsMenu"));
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "SettingsMenu"));
                var dialog = await Dialog(window);
                Assert.Equal("환경설정", dialog.Title);
                ViewerUi.Click(Find<CheckBox>(dialog, "SettingsSmooth"));
                ViewerUi.Click(Find<CheckBox>(dialog, "SettingsToolbar"));
                Find<NumericUpDown>(dialog, "SettingsJpegQuality").Value = 76;
                ViewerUi.SaveFrame(dialog, "settings-categories");
                ViewerUi.Click(Find<Button>(dialog, "SettingsApply"));
                await ViewerUi.Until(() => File.Exists(Path.Combine(paths.SettingsDirectory, "settings.ini")) && window.Actions.CanExecute("app.settings"));
                Assert.False(ViewerUi.Control<Border>(window, "ToolBarHost").IsVisible);
                Assert.Equal(BitmapInterpolationMode.HighQuality, RenderOptions.GetBitmapInterpolationMode(ViewerUi.Control<Image>(window, "Viewer")));
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                window = ViewerUi.Show();
                await window.InitializePreferencesAsync(paths);
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                Assert.True(ViewerUi.Control<CheckBox>(window, "SmoothCheck").IsChecked);
                Assert.False(ViewerUi.Control<Border>(window, "ToolBarHost").IsVisible);
                // Save As asks nothing about quality: the JPEG is encoded with the Preferences value (76).
                var output = Path.Combine(folder, "out.jpg");
                Assert.True(await window.SaveToAsync(output));
                Assert.Empty(window.OwnedWindows);
                using (var saved = new ImageMagick.MagickImage(output)) Assert.Equal(76u, saved.Quality);

                ViewerUi.Key(window, Key.OemComma, KeyModifiers.Control);
                dialog = await Dialog(window);
                ViewerUi.Click(Find<Button>(dialog, "SettingsReset"));
                Assert.False(Find<CheckBox>(dialog, "SettingsSmooth").IsChecked);
                Assert.True(Find<CheckBox>(dialog, "SettingsToolbar").IsChecked);
                ViewerUi.Click(Find<Button>(dialog, "SettingsCancel"));
                Assert.True(ViewerUi.Control<CheckBox>(window, "SmoothCheck").IsChecked);
                Assert.False(ViewerUi.Control<Border>(window, "ToolBarHost").IsVisible);
                ViewerUi.Key(window, Key.B, KeyModifiers.Control | KeyModifiers.Shift);
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                using var reloaded = new SettingsStore(paths);
                var stored = await reloaded.LoadAsync(TestContext.Current.CancellationToken);
                Assert.False(stored.Settings.Appearance.ShowStatusBar);
                Assert.True(stored.Settings.Viewer.Smooth);
                Assert.Equal(76, stored.Settings.Export.JpegQuality);
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                Directory.Delete(folder, true);
            }
            return 0;
        });

    [Fact]
    public Task FutureSettingsAreSessionOnlyAndOriginalFileIsPreserved()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-ui-future-settings-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            paths.EnsureSettingsDirectory();
            var file = Path.Combine(paths.SettingsDirectory, "settings.ini");
            const string text = "{\"schemaVersion\":99,\"unknown\":\"preserve me\"}";
            File.WriteAllText(file, text);
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                Assert.Contains("덮어쓰지", ViewerUi.Control<TextBlock>(window, "StatusText").Text);
                ViewerUi.Key(window, Key.OemComma, KeyModifiers.Control);
                var dialog = await Dialog(window);
                Assert.Equal("이 세션에 적용", Find<Button>(dialog, "SettingsApply").Content);
                ViewerUi.Click(Find<CheckBox>(dialog, "SettingsSmooth"));
                ViewerUi.Click(Find<Button>(dialog, "SettingsApply"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                Assert.True(ViewerUi.Control<CheckBox>(window, "SmoothCheck").IsChecked);
                window.Close();
                Assert.Equal(text, File.ReadAllText(file));
            }
            finally { window.Close(); Directory.Delete(folder, true); }
            return 0;
        });

    [Fact]
    public Task FailedSettingsWriteKeepsOldFileAndClosingCanBeCancelledOrDiscarded()
        => ViewerUi.Run(async () =>
        {
            if (!OperatingSystem.IsWindows()) return 0; // the denied-replace handle below exercises Windows sharing
            var folder = Directory.CreateTempSubdirectory("picvium-ui-settings-failure-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            using (var seed = new SettingsStore(paths))
            {
                await seed.LoadAsync(TestContext.Current.CancellationToken);
                await seed.SaveAsync(new(), TestContext.Current.CancellationToken);
            }
            var file = Path.Combine(paths.SettingsDirectory, "settings.ini");
            var bytes = File.ReadAllBytes(file);
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                using (var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ViewerUi.Key(window, Key.OemComma, KeyModifiers.Control);
                    var dialog = await Dialog(window);
                    ViewerUi.Click(Find<CheckBox>(dialog, "SettingsSmooth"));
                    ViewerUi.Click(Find<Button>(dialog, "SettingsApply"));
                    await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "StatusText").Text?.Contains("환경설정을 저장하지 못했습니다") == true);
                    Assert.Equal(bytes, File.ReadAllBytes(file));
                    Assert.True(ViewerUi.Control<CheckBox>(window, "SmoothCheck").IsChecked);
                    window.Close();
                    dialog = await Dialog(window);
                    Assert.Equal("환경설정 저장", dialog.Title);
                    ViewerUi.Click(Find<Button>(dialog, "ChoiceButton2"));
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 0 && window.IsVisible);
                    window.Close();
                    dialog = await Dialog(window);
                    ViewerUi.Click(Find<Button>(dialog, "ChoiceButton1"));
                    await ViewerUi.Until(() => !window.IsVisible);
                }
                Assert.Equal(bytes, File.ReadAllBytes(file));
            }
            finally { window.Close(); Directory.Delete(folder, true); }
            return 0;
        });
    [Fact]
    public Task WindowPlacementSurvivesRestartAndMaximizeOrMinimizeKeepsNormalGeometry()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-ui-window-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            var token = TestContext.Current.CancellationToken;
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
                Assert.NotNull(screen);
                var work = screen!.WorkingArea;
                var target = new Avalonia.PixelPoint(work.X + 40, work.Y + 30);
                window.Position = target;
                window.Width = 900; window.Height = 600;
                await ViewerUi.Settle();
                window.WindowState = WindowState.Maximized;
                await ViewerUi.Settle();
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                WindowSettings stored;
                using (var store = new SettingsStore(paths)) stored = (await store.LoadAsync(token)).Settings.Window;
                Assert.True(stored.Maximized);
                Assert.Equal((target.X, target.Y, 900d, 600d), (stored.NormalBounds!.X, stored.NormalBounds.Y, stored.NormalBounds.Width, stored.NormalBounds.Height));

                window = ViewerUi.Show();
                await window.InitializePreferencesAsync(paths);
                Assert.Equal(WindowState.Maximized, window.WindowState);
                window.WindowState = WindowState.Normal;
                await ViewerUi.Settle();
                Assert.Equal(target, window.Position);
                Assert.Equal((900d, 600d), (window.ClientSize.Width, window.ClientSize.Height));
                // Closing while minimized keeps the last real normal geometry and the normal state.
                window.WindowState = WindowState.Minimized;
                await ViewerUi.Settle();
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                using (var store = new SettingsStore(paths)) stored = (await store.LoadAsync(token)).Settings.Window;
                Assert.False(stored.Maximized);
                Assert.Equal((target.X, target.Y, 900d, 600d), (stored.NormalBounds!.X, stored.NormalBounds.Y, stored.NormalBounds.Width, stored.NormalBounds.Height));
            }
            finally
            {
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                Directory.Delete(folder, true);
            }
            return 0;
        });
    [Theory]
    [InlineData(false, 1000, 720)]
    [InlineData(false, 600, 600)]
    [InlineData(true, 1000, 1000)]
    public Task EmptyStartupLimitsTallSavedHeightWhileAStartupImageKeepsItsPlacement(bool openImage, double savedHeight, double expectedHeight)
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-compact-start-").FullName;
            var paths = ViewerUi.UserPaths(folder);
            var token = TestContext.Current.CancellationToken;
            var window = new Picvium.App.MainWindow();
            try
            {
                var screen = window.Screens.Primary!;
                var work = screen.WorkingArea;
                using (var store = new SettingsStore(paths))
                {
                    await store.LoadAsync(token);
                    await store.SaveAsync(new PicviumSettings
                    {
                        Window = new WindowSettings { NormalBounds = new WindowBounds
                        {
                            X = work.X + 20, Y = work.Y + 20, Width = 1100, Height = savedHeight,
                            Scaling = screen.Scaling, ScreenX = work.X, ScreenY = work.Y,
                            ScreenWidth = work.Width, ScreenHeight = work.Height, ScreenName = screen.DisplayName,
                        } },
                    }, token);
                }
                var ready = window.InitializePreferencesAsync(paths);
                if (openImage) window.OpenWhenShown(ViewerUi.Fixture("pillow.bmp"));
                await ready;
                window.Show();
                await ViewerUi.Settle();
                if (openImage) await ViewerUi.Until(() => ViewerUi.Control<Image>(window, "Viewer").IsVisible);
                Assert.Equal(1100, window.ClientSize.Width, 3);
                Assert.Equal(expectedHeight, window.ClientSize.Height, 3);
                Assert.Equal(new Avalonia.PixelPoint(work.X + 20, work.Y + 20), window.Position);
                ViewerUi.SaveFrame(window, openImage ? "startup-image-keeps-height" : "startup-empty-" + savedHeight);
                if (!openImage && savedHeight == 1000 && Environment.GetEnvironmentVariable("PICVIUM_UI_LANGUAGES") == "1")
                {
                    window.Width = 640;
                    foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                    {
                        await LanguageService.ApplyAsync(language);
                        await ViewerUi.Settle();
                        var empty = ViewerUi.Control<StackPanel>(window, "EmptyState");
                        var host = ViewerUi.Control<Border>(window, "ViewerHost");
                        Assert.True(empty.Bounds.Width <= host.Bounds.Width + 1 && empty.Bounds.Height <= host.Bounds.Height + 1);
                        Assert.Equal(720, window.ClientSize.Height, 3);
                        ViewerUi.SaveFrame(window, "startup-empty-720-" + language);
                    }
                    await LanguageService.ApplyAsync("ko");
                    window.Width = 1100;
                }
                // Subsequent user resizing remains unrestricted during this session.
                window.Height = 900;
                await ViewerUi.Settle();
                Assert.Equal(900, window.ClientSize.Height, 3);
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                using var check = new SettingsStore(paths);
                var stored = (await check.LoadAsync(token)).Settings.Window.NormalBounds!;
                Assert.Equal(900, stored.Height, 3);
                Assert.Equal(1100, stored.Width, 3);
            }
            finally
            {
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                Directory.Delete(folder, true);
            }
            return 0;
        });
}
