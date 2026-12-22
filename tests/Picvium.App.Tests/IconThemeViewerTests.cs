using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Picvium.App.Localization;
using Picvium.Core.Settings;
using Picvium.Core.Theming;

namespace Picvium.App.Tests;

// T-ICON-01: toolbar icon themes chosen from Tools > Icon Theme, applied without restarting.
public sealed class IconThemeViewerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>An installed (non-portable) layout, so user themes come from the settings folder of this test.</summary>
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => false;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }

    [Fact]
    public void TheDefaultThemeIsASingleThemeArchiveCoveringEveryToolbarIcon()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "themes", "default.theme");
        using var archive = ZipFile.OpenRead(path);
        using var manifest = JsonDocument.Parse(archive.GetEntry("theme.json")!.Open());
        var icons = manifest.RootElement.GetProperty("icons").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        foreach (var file in icons.Values) Assert.NotNull(archive.GetEntry(file));
        var theme = Assert.Single(IconThemes.Discover([Path.Combine(AppContext.BaseDirectory, "themes")]), t => t.Id == IconThemes.DefaultId);
        Assert.True(theme.IsArchive); Assert.Equal(path, theme.Location);
        using var package = IconThemes.Open(theme);
        foreach (var key in icons.Keys) Assert.NotEmpty(package.TryRead(key)!.Data);
        foreach (var language in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
            Assert.NotEqual("", theme.DisplayName(language));
        Assert.Equal("기본", theme.DisplayName("ko"));
        Assert.Contains(MainWindow.PauseIconKey, icons.Keys);
        foreach (var id in new[] { "file.open", "file.openFolder", "file.saveAs", "nav.prev", "nav.next", "view.zoomIn", "view.zoomOut", "view.fit",
            "view.actualSize", "edit.rotateCcw", "edit.rotateCw", "edit.resize", "edit.crop", "view.fullScreen", "panel.metadata", "view.playPause",
            "view.previousPage", "view.nextPage", "view.thumbnails", "app.settings", "app.customizeToolbar" })
            Assert.Contains(id, icons.Keys);
    }

    [Fact]
    public Task ThemesFromTheMenuSwapIconsKeepFallbacksPersistAndReturnToDefault()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-icon-theme-ui-").FullName;
            var themes = Directory.CreateDirectory(Path.Combine(folder, "themes")).FullName;
            // A folder theme with one SVG and one damaged icon, and a zipped theme with a PNG.
            var pack = Directory.CreateDirectory(Path.Combine(themes, "Mono")).FullName;
            File.WriteAllText(Path.Combine(pack, "theme.json"), """{ "format": 1, "kind": "icons", "name": "Mono", "author": "Tester" }""");
            File.WriteAllText(Path.Combine(pack, "view.zoomIn.svg"), """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><circle cx="10" cy="10" r="8" fill="#222"/></svg>""");
            File.WriteAllText(Path.Combine(pack, "view.zoomOut.svg"), "<svg damaged");
            using (var zip = ZipFile.Open(Path.Combine(themes, "Blocks.theme"), ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("Blocks/theme.json").Open()))
                    writer.Write("""{ "format": 1, "name": "Blocks", "icons": { "file.open": "open.png" } }""");
                using var png = TestImageBytes.Png(64, 64);
                using var entry = zip.CreateEntry("Blocks/open.png").Open();
                png.CopyTo(entry);
            }
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(new Paths(folder)); await ViewerUi.Settle();
                await ViewerUi.Until(() => window.IconThemeLoading?.IsCompleted == true);
                var zoomIn = ViewerUi.Control<Button>(window, "ZoomInButton"); var zoomOut = ViewerUi.Control<Button>(window, "ZoomOutButton");
                var open = ViewerUi.Control<Button>(window, "OpenButton");
                Assert.Equal(IconThemes.DefaultId, window.ActiveIconTheme);
                Assert.IsType<Image>(zoomIn.Content); // the default theme is read from default.theme too
                var builtinZoomOut = zoomOut.Content;

                var tools = ViewerUi.Control<MenuItem>(window, "ToolsMenu"); tools.Open(); await ViewerUi.Settle();
                var menu = ViewerUi.Control<MenuItem>(window, "IconThemeMenu");
                menu.Open(); await ViewerUi.Settle();
                var choices = menu.Items.OfType<MenuItem>().Where(i => (string?)i.Tag == "app.iconTheme").ToArray();
                Assert.Equal(["default", "Blocks", "Mono"], choices.Select(i => (string)i.CommandParameter!));
                Assert.Equal("기본", choices[0].Header);
                Assert.Equal("Mono (Tester)", choices[2].Header);
                Assert.True(choices[0].IsChecked);
                ViewerUi.SavePopup(menu, "icon-theme-menu");

                ViewerUi.Click(choices[2]); await ViewerUi.Until(() => window.ActiveIconTheme == "Mono"); // the menu row runs app.iconTheme
                await window.IconThemeLoading!;
                Assert.Equal("Mono", window.ActiveIconTheme);
                Assert.IsType<Image>(zoomIn.Content);
                Assert.IsNotType<Image>(open.Content); // not in this theme: the built-in vector icon
                Assert.IsNotType<Image>(zoomOut.Content); // damaged in this theme: the built-in icon
                if (menu.IsSubMenuOpen) menu.Close();
                if (tools.IsSubMenuOpen) tools.Close();
                ViewerUi.SaveFrame(window, "icon-theme-mono");

                await window.SelectIconThemeAsync("Blocks");
                var bitmap = Assert.IsAssignableFrom<Bitmap>(Assert.IsType<Image>(open.Content).Source);
                Assert.True(bitmap.PixelSize.Width <= 20 * window.RenderScaling + 1);
                Assert.IsNotType<Image>(zoomIn.Content);
                // The customization dialog shows the same themed and built-in icons as the toolbar.
                ViewerUi.Click(ViewerUi.Control<Button>(window, "ToolbarCustomizeButton"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1); await ViewerUi.Settle();
                var dialog = window.OwnedWindows[0];
                var rows = dialog.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ToolbarChosen").GetVisualDescendants().OfType<StackPanel>()
                    .Where(r => r.Children.Count == 2 && r.Children[0] is Panel { Width: 20 }).ToArray();
                Assert.Contains(rows, r => ((Panel)r.Children[0]).Children.FirstOrDefault() is Image);
                Assert.Contains(rows, r => ((Panel)r.Children[0]).Children.FirstOrDefault() is Avalonia.Controls.Shapes.Path or Panel);
                ViewerUi.SaveFrame(dialog, "icon-theme-customize");
                dialog.Close(); await ViewerUi.Settle();
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);

                using (var store = new SettingsStore(new Paths(folder)))
                    Assert.Equal("Blocks", (await store.LoadAsync(Token)).Settings.Appearance.IconTheme);
                window = ViewerUi.Show(); await window.InitializePreferencesAsync(new Paths(folder)); await ViewerUi.Settle();
                await ViewerUi.Until(() => window.IconThemeLoading?.IsCompleted == true);
                Assert.Equal("Blocks", window.ActiveIconTheme);
                Assert.IsType<Image>(ViewerUi.Control<Button>(window, "OpenButton").Content);

                await window.SelectIconThemeAsync(IconThemes.DefaultId);
                Assert.IsType<Image>(ViewerUi.Control<Button>(window, "ZoomOutButton").Content);
                window.Close(); await ViewerUi.Until(() => !window.IsVisible);
                using (var store = new SettingsStore(new Paths(folder)))
                    Assert.Null((await store.LoadAsync(Token)).Settings.Appearance.IconTheme);
                Assert.NotNull(builtinZoomOut);
            }
            finally { window.Close(); await ViewerUi.Until(() => !window.IsVisible); Directory.Delete(folder, true); }
            return 0;
        });

    [Fact]
    public Task OpenThemeFolderUsesTheUserThemeFolderAndLanguageChangesRenameTheDefault()
        => ViewerUi.Run(async () =>
        {
            var folder = Directory.CreateTempSubdirectory("picvium-icon-theme-folder-").FullName;
            var opened = new List<string>();
            var original = Picvium.App.Platform.DesktopShell.OpenFolder;
            Picvium.App.Platform.DesktopShell.OpenFolder = (_, path) => { opened.Add(path); return Task.FromResult(true); };
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(new Paths(folder)); await ViewerUi.Settle();
                var tools = ViewerUi.Control<MenuItem>(window, "ToolsMenu"); tools.Open(); await ViewerUi.Settle();
                var menu = ViewerUi.Control<MenuItem>(window, "IconThemeMenu");
                menu.Open(); await ViewerUi.Settle();
                ViewerUi.Click(menu.Items.OfType<MenuItem>().Single(i => i.Name == "IconThemeFolderMenu")); await ViewerUi.Settle();
                Assert.Equal([Path.Combine(folder, "themes")], opened);
                menu.Close(); tools.Close();
                await LanguageService.ApplyAsync("en"); await ViewerUi.Settle();
                tools.Open(); await ViewerUi.Settle(); menu.Open(); await ViewerUi.Settle();
                Assert.Equal("Default", menu.Items.OfType<MenuItem>().First().Header);
                Assert.Equal("Open Theme Folder", menu.Items.OfType<MenuItem>().Single(i => i.Name == "IconThemeFolderMenu").Header);
                menu.Close(); tools.Close();
            }
            finally
            {
                Picvium.App.Platform.DesktopShell.OpenFolder = original;
                window.Close(); await ViewerUi.Until(() => !window.IsVisible); await LanguageService.ApplyAsync("ko"); Directory.Delete(folder, true);
            }
            return 0;
        });
}

internal static class TestImageBytes
{
    /// <summary>A small blue PNG through the imaging engine (test setup only).</summary>
    public static MemoryStream Png(int width, int height)
    {
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < pixels.Length; i += 3) (pixels[i], pixels[i + 1], pixels[i + 2]) = (65, 105, 225);
        using var image = new ImageMagick.MagickImage(pixels, new ImageMagick.PixelReadSettings((uint)width, (uint)height, ImageMagick.StorageType.Char, "RGB"));
        return new MemoryStream(image.ToByteArray(ImageMagick.MagickFormat.Png));
    }
}
