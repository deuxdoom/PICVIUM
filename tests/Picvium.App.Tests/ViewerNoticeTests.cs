using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Settings;
using Picvium.Imaging;

namespace Picvium.App.Tests;

// B-64: delayed loading notice, wallpaper progress, unusable selections and inline input errors.
public sealed class ViewerNoticeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-notice-").FullName;
    public ViewerNoticeTests()
    {
        foreach (var name in new[] { "a.bmp", "b.bmp" }) File.Copy(ViewerUi.Fixture("pillow.bmp"), At(name));
        File.WriteAllText(At("notes.txt"), "not an image");
        File.Copy(ViewerUi.Fixture("pillow.bmp"), At("picture-without-extension"));
        Directory.CreateDirectory(At("one")); Directory.CreateDirectory(At("two"));
    }
    public void Dispose() => Directory.Delete(_folder, recursive: true);
    private string At(string name) => Path.Combine(_folder, name);
    private static string? Notice(MainWindow window)
        => ViewerUi.Control<Border>(window, "StatusBanner").IsVisible ? ViewerUi.Control<TextBlock>(window, "StatusText").Text : null;
    private static T Find<T>(Window window, string name) where T : Control
        => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public Task LoadingNoticeAppearsOnlyAfterANoticeableDelay()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            var gate = (SemaphoreSlim)typeof(MainWindow).GetField("ViewerDecodeSlot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var banner = ViewerUi.Control<Border>(window, "StatusBanner");
            var shown = 0;
            banner.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Visual.IsVisibleProperty && banner.IsVisible) shown++; };
            await gate.WaitAsync(TestContext.Current.CancellationToken);
            var held = true;
            try
            {
                var opening = ViewerUi.Open(window, At("a.bmp"));
                Assert.Null(Notice(window));
                await ViewerUi.Until(() => Notice(window) == L.F("status.loading", "a.bmp"));
                gate.Release(); held = false;
                await opening;
                Assert.Null(Notice(window));
                Assert.Equal(1, shown);
                await ViewerUi.Open(window, At("b.bmp"));
                await Task.Delay(300, TestContext.Current.CancellationToken);
                Assert.Equal(1, shown); // a quick picture never flashes the notice, also not after it is on screen
            }
            finally { if (held) gate.Release(); window.Close(); }
            return 0;
        });

    [Fact]
    public Task WallpaperReportsProgressRunsOnceAndClosesItsNotice()
        => ViewerUi.Run(async () =>
        {
            if (!DesktopShell.CanSetWallpaper) return 0;
            var (set, folder) = (DesktopShell.SetWallpaper, DesktopShell.WallpaperFolder);
            using var release = new ManualResetEventSlim();
            var calls = 0;
            DesktopShell.WallpaperFolder = At("wallpaper");
            DesktopShell.SetWallpaper = (_, _) => { Interlocked.Increment(ref calls); release.Wait(5000); };
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, At("a.bmp"));
                var first = window.Actions.ExecuteAsync("tools.wallpaperFill");
                Assert.Equal(L.T("tools.wallpaperSetting"), Notice(window));
                Assert.False(window.Actions.CanExecute("tools.wallpaperFit"));
                Assert.False(window.Actions.CanExecute("file.delete"));
                await ViewerUi.Until(() => Volatile.Read(ref calls) == 1);
                await window.Actions.ExecuteAsync("tools.wallpaperFit");
                release.Set(); await first;
                Assert.Equal(1, calls);
                Assert.Equal(L.F("tools.wallpaperSet", L.T("tools.wallpaperFill")), Notice(window));
                Assert.NotNull(ViewerUi.Field<IDisposable?>(window, "_statusDismissal"));
                Assert.True(window.Actions.CanExecute("tools.wallpaperFit"));
            }
            finally { release.Set(); (DesktopShell.SetWallpaper, DesktopShell.WallpaperFolder) = (set, folder); window.Close(); }
            return 0;
        });

    [Fact]
    public Task SelectionsKeepOnlyPicturesAndExplainWhenThereAreNone()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, At("a.bmp"));
                await window.OpenSelectionAsync([At("one"), At("two"), At("notes.txt")]);
                Assert.Equal(L.T("status.noOpenable"), Notice(window));
                Assert.Equal(At("a.bmp"), ViewerUi.Field<string>(window, "_shownPath"));
                await window.OpenSelectionAsync([At("notes.txt"), At("b.bmp"), At("picture-without-extension")]);
                Assert.Null(Notice(window));
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text == "[1/2]");
                Assert.Equal(2, ViewerUi.Field<string[]>(window, "_selectionPaths").Length);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task KeywordLimitsAndClipboardResultsAreExplained()
        => ViewerUi.Run(async () =>
        {
            var edit = new MetadataEditWindow(null);
            edit.Show(); await ViewerUi.Settle();
            try
            {
                var keywords = Find<TextBox>(edit, "MetadataKeywords"); var error = Find<TextBlock>(edit, "MetadataKeywordsError");
                keywords.Text = string.Join('\n', Enumerable.Range(0, 101).Select(i => "k" + i));
                await EditorWindowTests.Click(Find<Button>(edit, "MetadataEditApply"));
                Assert.True(edit.IsVisible); Assert.True(error.IsVisible);
                Assert.Equal(L.T("meta.keywordsInvalid"), error.Text);
                ViewerUi.SaveFrame(edit, "b64-keywords-error");
                keywords.Text = "one\ttwo";
                await ViewerUi.Until(() => !error.IsVisible);
                await EditorWindowTests.Click(Find<Button>(edit, "MetadataEditApply"));
                await ViewerUi.Until(() => !edit.IsVisible);
            }
            finally { edit.Close(); }
            if (ViewerUi.NativeDesktop) return 0; // The real clipboard belongs to the user.
            var tags = new MetadataTagsWindow([new("EXIF", "Artist", "Picvium")]);
            tags.Show(); await ViewerUi.Settle();
            try
            {
                await EditorWindowTests.Click(Find<Button>(tags, "TagsCopy"));
                await ViewerUi.Until(() => Find<TextBlock>(tags, "TagsStatus").Text == L.T("clipboard.copied"));
                Assert.Contains("Artist", await tags.Clipboard!.TryGetTextAsync());
            }
            finally { tags.Close(); }
            return 0;
        });

    [Fact]
    public Task MistypedBackgroundColorStaysWithItsReason()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show();
            try
            {
                var original = new PicviumSettings();
                var result = SettingsWindow.ShowAsync(owner, original, true, null);
                await ViewerUi.Until(() => owner.OwnedWindows.OfType<SettingsWindow>().Any());
                var dialog = owner.OwnedWindows.OfType<SettingsWindow>().Single(); await ViewerUi.Settle();
                var color = Find<TextBox>(dialog, "SettingsBackgroundColor"); var error = Find<TextBlock>(dialog, "SettingsBackgroundColorError");
                Assert.False(error.IsVisible);
                color.Text = "#12345";
                await EditorWindowTests.Click(Find<Button>(dialog, "SettingsApply"));
                Assert.True(dialog.IsVisible); Assert.True(error.IsVisible); Assert.Equal("#12345", color.Text);
                await ViewerUi.Settle();
                ViewerUi.SaveFrame(dialog, "b64-settings-color-error");
                var scroll = error.FindAncestorOfType<ScrollViewer>()!;
                Assert.InRange(error.TranslatePoint(new(0, error.Bounds.Height), scroll)!.Value.Y, 1, scroll.Bounds.Height + 1);
                color.Text = "#123456";
                await ViewerUi.Until(() => !error.IsVisible);
                await EditorWindowTests.Click(Find<Button>(dialog, "SettingsApply"));
                Assert.Equal("#123456", (await result)!.Viewer.BackgroundColor);
            }
            finally { foreach (var window in owner.OwnedWindows.ToArray()) window.Close(); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task WarningTextIsReadableInBothPalettes()
        => ViewerUi.Run(() =>
        {
            static double Luminance(Color color)
            {
                static double Linear(byte value) { var v = value / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
                return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
            }
            var light = new Window(); var graphite = new Window(); EditorAppearance.Apply(graphite);
            foreach (var window in new[] { light, graphite })
            {
                Color Brush(string key) => ((ISolidColorBrush)window.FindResource(key)!).Color;
                foreach (var surface in new[] { "Background", "Surface", "SurfaceElevated" })
                {
                    var (text, back) = (Luminance(Brush("DangerText")), Luminance(Brush(surface)));
                    Assert.True((Math.Max(text, back) + 0.05) / (Math.Min(text, back) + 0.05) >= 4.5, surface);
                }
                window.Close();
            }
            return Task.FromResult(0);
        });
}
