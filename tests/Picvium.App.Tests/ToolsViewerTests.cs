using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Platform;

namespace Picvium.App.Tests;

// T-UI-02 Tools/Help menus, image copy and delete, through the real MainWindow. The operating-system actions
// (recycle bin, wallpaper, file manager, browser) are replaced: the tests never touch the user's desktop.
public sealed class ToolsViewerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-tools-").FullName;
    private readonly Action<string> _recycle = DesktopShell.Recycle;
    private readonly Action<string, WallpaperStyle> _setWallpaper = DesktopShell.SetWallpaper;
    private readonly Action<string> _reveal = DesktopShell.Reveal;
    private readonly Func<TopLevel, Uri, Task<bool>> _openUri = DesktopShell.OpenUri;
    private readonly string _wallpaperFolder = DesktopShell.WallpaperFolder;

    public ToolsViewerTests()
    {
        File.Copy(ViewerUi.Fixture("pillow.bmp"), Path.Combine(_folder, "a.bmp")); // 64x48 red|green / blue|white
        File.Copy(ViewerUi.Fixture("hand.pict"), Path.Combine(_folder, "b.pict"));
        DesktopShell.Recycle = _ => throw new InvalidOperationException("Recycle bin not replaced in this test.");
        DesktopShell.SetWallpaper = (_, _) => throw new InvalidOperationException("Wallpaper not replaced in this test.");
        DesktopShell.Reveal = _ => throw new InvalidOperationException("File manager not replaced in this test.");
        DesktopShell.OpenUri = (_, _) => throw new InvalidOperationException("Browser not replaced in this test.");
        DesktopShell.WallpaperFolder = Path.Combine(_folder, "wallpaper");
    }

    public void Dispose()
    {
        DesktopShell.Recycle = _recycle;
        DesktopShell.SetWallpaper = _setWallpaper;
        DesktopShell.Reveal = _reveal;
        DesktopShell.OpenUri = _openUri;
        DesktopShell.WallpaperFolder = _wallpaperFolder;
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public Task DeleteAsksThenRecyclesAndShowsTheNextImage()
        => ViewerUi.Run(async () =>
        {
            Assert.Equal(OperatingSystem.IsWindows(), DesktopShell.CanRecycle);
            if (!DesktopShell.CanRecycle)
                return 0; // hidden elsewhere (D-043)
            var recycled = new List<string>();
            DesktopShell.Recycle = path =>
            {
                recycled.Add(path);
                File.Delete(path); // a copy in the test folder
            };
            var window = ViewerUi.Show(1200, 800);
            try
            {
                var a = Path.Combine(_folder, "a.bmp");
                await ViewerUi.Open(window, a);
                var position = ViewerUi.Control<TextBlock>(window, "PositionInfo");
                await ViewerUi.Until(() => position.Text == "[1/2]");
                Assert.True(ViewerUi.Control<MenuItem>(window, "DeleteMenu").IsEnabled);

                // Del asks first; cancel keeps the file.
                ViewerUi.Key(window, Key.Delete);
                var dialog = await Dialog(window);
                Assert.Contains("a.bmp", Find<TextBlock>(dialog, "ChoiceMessage").Text);
                ViewerUi.Click(Find<Button>(dialog, "ChoiceButton1"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                Assert.Empty(recycled);
                Assert.True(File.Exists(a));

                // Confirmed: to the recycle bin, the next image is shown and the list shrinks.
                ViewerUi.Key(window, Key.Delete);
                ViewerUi.Click(Find<Button>(await Dialog(window), "ChoiceButton0"));
                await ViewerUi.Until(() => window.Title == "b.pict - Picvium");
                Assert.Equal([a], recycled);
                await ViewerUi.Until(() => position.Text == "[1/1]");
                Assert.Contains("휴지통", ViewerUi.Control<TextBlock>(window, "StatusText").Text);
                await NoticeDisappears(window);

                // Deleting the last image returns to the start screen.
                ViewerUi.Key(window, Key.Delete);
                ViewerUi.Click(Find<Button>(await Dialog(window), "ChoiceButton0"));
                await ViewerUi.Until(() => ViewerUi.Control<StackPanel>(window, "EmptyState").IsVisible);
                Assert.Equal(2, recycled.Count);
                Assert.Equal("Picvium", window.Title);
                Assert.False(ViewerUi.Control<Image>(window, "Viewer").IsVisible);
                Assert.Equal("이미지 없음", ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
                Assert.False(ViewerUi.Control<MenuItem>(window, "DeleteMenu").IsEnabled);
                Assert.False(ViewerUi.Control<MenuItem>(window, "CopyImageMenu").IsEnabled);
                Assert.False(ViewerUi.Control<MenuItem>(window, "NextImageMenu").IsEnabled);
                ViewerUi.Key(window, Key.Delete); // nothing to delete: no question
                await ViewerUi.Settle();
                Assert.Empty(window.OwnedWindows);
                await NoticeDisappears(window);
            }
            finally
            {
                window.Close();
            }
            return 0;
        });

    [Fact]
    public Task ConsecutiveDeletesRestartTheNoticeAndKeepLaterErrors()
        => ViewerUi.Run(async () =>
        {
            if (!DesktopShell.CanRecycle) return 0;
            File.Copy(ViewerUi.Fixture("pillow.bmp"), Path.Combine(_folder, "c.bmp"));
            DesktopShell.Recycle = File.Delete; // test copies only
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await ViewerUi.Open(window, Path.Combine(_folder, "a.bmp"));
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text == "[1/3]");
                var status = ViewerUi.Control<TextBlock>(window, "StatusText");
                var banner = ViewerUi.Control<Border>(window, "StatusBanner");
                ViewerUi.Key(window, Key.Delete);
                ViewerUi.Click(Find<Button>(await Dialog(window), "ChoiceButton0"));
                await ViewerUi.Until(() => status.Text?.StartsWith("a.bmp을(를) 휴지통") == true);
                await Task.Delay(1500);

                ViewerUi.Key(window, Key.Delete);
                ViewerUi.Click(Find<Button>(await Dialog(window), "ChoiceButton0"));
                await ViewerUi.Until(() => status.Text?.StartsWith("b.pict을(를) 휴지통") == true);
                await Task.Delay(1700); // the first notice's three seconds have elapsed
                Assert.True(banner.IsVisible);
                Assert.StartsWith("b.pict", status.Text);

                DesktopShell.Recycle = _ => throw new IOException("in use");
                ViewerUi.Key(window, Key.Delete);
                ViewerUi.Click(Find<Button>(await Dialog(window), "ChoiceButton0"));
                await ViewerUi.Until(() => status.Text?.Contains("휴지통으로 옮기지 못했습니다") == true);
                await Task.Delay(1700); // the second notice must not dismiss the new error
                Assert.True(banner.IsVisible);
                Assert.Contains("in use", status.Text);
                Assert.Equal("c.bmp - Picvium", window.Title);
                Assert.True(File.Exists(Path.Combine(_folder, "c.bmp")));
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task FailedRecycleKeepsTheImage()
        => ViewerUi.Run(async () =>
        {
            if (!DesktopShell.CanRecycle)
                return 0;
            DesktopShell.Recycle = _ => throw new IOException("in use");
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await ViewerUi.Open(window, Path.Combine(_folder, "a.bmp"));
                ViewerUi.Key(window, Key.Delete);
                ViewerUi.Click(Find<Button>(await Dialog(window), "ChoiceButton0"));
                var status = ViewerUi.Control<TextBlock>(window, "StatusText");
                await ViewerUi.Until(() => status.Text?.Contains("휴지통으로 옮기지 못했습니다") == true);
                Assert.Equal("a.bmp - Picvium", window.Title);
                Assert.Equal("[1/2]", ViewerUi.Control<TextBlock>(window, "PositionInfo").Text);
            }
            finally
            {
                window.Close();
            }
            return 0;
        });

    [Fact]
    public Task WallpaperSavesTheEditedImageAndKeepsTheSource()
        => ViewerUi.Run(async () =>
        {
            if (!DesktopShell.CanSetWallpaper)
                return 0;
            var calls = new List<(string Path, WallpaperStyle Style)>();
            DesktopShell.SetWallpaper = (path, style) => calls.Add((path, style));
            var source = Path.Combine(_folder, "a.bmp");
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await ViewerUi.Open(window, source);
                var editor = await EditorWindowTests.Open(window);
                await EditorWindowTests.Select(editor, "Rotate");
                await EditorWindowTests.Click(EditorWindowTests.Find<Button>(editor, "EditorRotateRight"));
                await ViewerUi.Until(() => EditorWindowTests.Find<Button>(editor, "EditorSaveButton").IsEnabled);
                Assert.True(await editor.SaveEditorToAsync(Path.Combine(_folder, "edited.png"))); editor.Close();
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text?.StartsWith("48 × 64") == true);
                await ViewerUi.Until(() => window.Actions.CanExecute("edit.mode")); window.Activate();

                // 도구 > 바탕화면으로 설정 > 맞춤
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ToolsMenu"));
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "WallpaperMenu"));
                await ViewerUi.Settle();
                Assert.True(ViewerUi.Control<MenuItem>(window, "ToolsMenu").IsSubMenuOpen, "Tools menu closed");
                Assert.True(ViewerUi.Control<MenuItem>(window, "WallpaperMenu").IsEnabled, "Wallpaper unavailable after editor save");
                Assert.True(ViewerUi.Control<MenuItem>(window, "WallpaperMenu").IsSubMenuOpen, "Wallpaper menu closed");
                ViewerUi.SavePopup(ViewerUi.Control<MenuItem>(window, "WallpaperMenu"), "tools-wallpaper-menu");
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "WallpaperFitMenu"));
                await ViewerUi.Until(() => calls.Count == 1);

                var expected = Path.Combine(_folder, "wallpaper", "wallpaper.png");
                Assert.Equal((expected, WallpaperStyle.Fit), calls[0]);
                foreach (var style in Enum.GetValues<WallpaperStyle>())
                {
                    await ViewerUi.Settle(); ViewerUi.RightClick(ViewerUi.Control<Border>(window, "ViewerHost"), new Avalonia.Point(30, 30));
                    await ViewerUi.Settle();
                    var contextWallpaper = ViewerUi.Control<MenuItem>(window, "ContextWallpaperMenu");
                    Assert.True(contextWallpaper.IsEnabled, $"Wallpaper disabled at {style}");
                    ViewerUi.Click(contextWallpaper);
                    Assert.True(contextWallpaper.IsSubMenuOpen, $"Wallpaper submenu closed at {style}; context={ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu").IsOpen}");
                    await ViewerUi.Settle();
                    var contextStyle = ViewerUi.Control<MenuItem>(window, "ContextWallpaper" + style + "Menu");
                    Assert.True(contextWallpaper.IsSubMenuOpen, $"Wallpaper submenu closed after settling at {style}; context={ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu").IsOpen}");
                    Assert.True(TopLevel.GetTopLevel(contextStyle) is not null, $"Wallpaper {style} detached, parent={contextWallpaper.IsSubMenuOpen}, visible={contextStyle.IsVisible}, count={contextWallpaper.Items.Count}");
                    ViewerUi.Click(contextStyle);
                    await ViewerUi.Until(() => calls.Count == (int)style + 2);
                    Assert.Equal((expected, style), calls[^1]);
                }
                using (var saved = new Bitmap(expected))
                {
                    Assert.Equal(new Avalonia.PixelSize(48, 64), saved.PixelSize);
                    Assert.Equal([0, 0, 255, 255], ViewerUi.Pixel(saved, 5, 5));
                }
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                Assert.StartsWith("edited.png", window.Title);
                Assert.Contains("가운데", ViewerUi.Control<TextBlock>(window, "StatusText").Text);
            }
            finally
            {
                window.Close();
                if (window.OwnedWindows.Count == 1) // the unsaved-edit question
                    ViewerUi.Click(Find<Button>(await Dialog(window), "ChoiceButton1"));
            }
            return 0;
        });

    [Fact]
    public Task CopyImagePutsTheShownPixelsOnTheClipboard()
        => ViewerUi.Run(async () =>
        {
            if (ViewerUi.NativeDesktop)
                return 0; // the real clipboard belongs to the user; covered headless
            var window = ViewerUi.Show(1200, 800);
            try
            {
                Assert.False(ViewerUi.Control<MenuItem>(window, "CopyImageMenu").IsEnabled);
                await ViewerUi.Open(window, Path.Combine(_folder, "a.bmp"));
                Assert.True(ViewerUi.Control<MenuItem>(window, "CopyImageMenu").IsEnabled);
                var editor = await EditorWindowTests.Open(window);
                await EditorWindowTests.Select(editor, "Rotate");
                await EditorWindowTests.Click(EditorWindowTests.Find<Button>(editor, "EditorRotateLeft"));
                await ViewerUi.Until(() => EditorWindowTests.Find<Button>(editor, "EditorSaveButton").IsEnabled);
                Assert.True(await editor.SaveEditorToAsync(Path.Combine(_folder, "edited.png"))); editor.Close();
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text?.StartsWith("48 × 64") == true);
                ViewerUi.Key(window, Key.C, KeyModifiers.Control);
                var status = ViewerUi.Control<TextBlock>(window, "StatusText");
                await ViewerUi.Until(() => status.Text?.Contains("클립보드") == true);

                // The copy outlives the shown bitmap (disposed when another image is shown).
                await ViewerUi.Open(window, Path.Combine(_folder, "b.pict"));
                await ViewerUi.Until(() => window.Title == "b.pict - Picvium");
                using var copied = await window.Clipboard!.TryGetBitmapAsync();
                Assert.NotNull(copied);
                Assert.Equal(new Avalonia.PixelSize(48, 64), copied.PixelSize);
                Assert.Equal([0, 255, 0, 255], ViewerUi.Pixel(copied, 5, 5));
            }
            finally
            {
                window.Close();
            }
            return 0;
        });

    [Fact]
    public Task RevealHomepageShortcutsAndAbout()
        => ViewerUi.Run(async () =>
        {
            var revealed = new List<string>();
            var opened = new List<Uri>();
            DesktopShell.Reveal = revealed.Add;
            DesktopShell.OpenUri = (_, uri) =>
            {
                opened.Add(uri);
                return Task.FromResult(true);
            };
            var window = ViewerUi.Show(1200, 800);
            try
            {
                Assert.False(ViewerUi.Control<MenuItem>(window, "RevealMenu").IsEnabled);
                var path = Path.Combine(_folder, "a.bmp");
                await ViewerUi.Open(window, path);

                // 도구 > 파일 위치 열기
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ToolsMenu"));
                await ViewerUi.Settle();
                ViewerUi.SavePopup(ViewerUi.Control<MenuItem>(window, "ToolsMenu"), "tools-menu");
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "RevealMenu"));
                await ViewerUi.Until(() => revealed.Count == 1);
                Assert.Equal(Path.GetFullPath(path), revealed[0]);

                // F1: every menu gesture, once, read from the live menus.
                ViewerUi.Key(window, Key.F1);
                var shortcuts = await Dialog(window);
                Assert.Equal("단축키 도움말", shortcuts.Title);
                var texts = shortcuts.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Contains("이미지 복사", texts);
                Assert.Contains("편집 모드", texts);
                Assert.Contains("보기 > 확대", texts);
                Assert.Contains("도움말 > 단축키 도움말", texts);
                Assert.Contains("Ctrl+C", texts);
                Assert.Contains("F1", texts);
                Assert.Contains("도구 > 왼쪽으로 회전", texts);
                Assert.DoesNotContain("편집 > 회전 하기 > 왼쪽으로 90° 회전", texts);
                Assert.Contains("포인터 위치 기준 확대/축소", texts);
                ViewerUi.SaveFrame(shortcuts, "help-shortcuts");
                shortcuts.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                Assert.True(window.IsVisible); // Esc closed the help, not the viewer

                // 도움말 > 홈페이지
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "HelpMenu"));
                await ViewerUi.Settle();
                ViewerUi.SavePopup(ViewerUi.Control<MenuItem>(window, "HelpMenu"), "help-menu");
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "HomepageMenu"));
                await ViewerUi.Until(() => opened.Count == 1);
                Assert.Equal(new Uri("https://deuxdoom.github.io/PICVIUM/"), opened[0]);

                // 도움말 > Picvium 정보: only an explicit click opens either external page.
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "HelpMenu"));
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "AboutMenu"));
                var about = await Dialog(window);
                Assert.StartsWith("버전 ", Find<TextBlock>(about, "AboutVersion").Text);
                Assert.NotNull(Find<Image>(about, "AboutLogo").Source);
                Assert.NotNull(Find<Image>(about, "AboutWordmark").Source);
                Assert.DoesNotContain(about.GetVisualDescendants(), c => c.Name is "AboutComponents" or "AboutLicenses");
                ViewerUi.SaveFrame(about, "help-about");
                Assert.Single(opened);
                ViewerUi.Click(Find<Button>(about, "AboutHomepage"));
                await ViewerUi.Until(() => opened.Count == 2);
                Assert.Equal(opened[0], opened[1]);
                var support = Find<Button>(about, "AboutSupport");
                Assert.Equal("후원하기", Avalonia.Automation.AutomationProperties.GetName(support));
                Assert.Equal("개발자에게 커피 한 잔", ToolTip.GetTip(support));
                ViewerUi.Click(support);
                await ViewerUi.Until(() => opened.Count == 3);
                Assert.Equal(new Uri("https://litt.ly/deuxdoom"), opened[2]);
                Assert.True(about.IsVisible);
                ViewerUi.Click(Find<Button>(about, "AboutClose"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 0);
                Assert.Equal(3, opened.Count);
            }
            finally
            {
                window.Close();
            }
            return 0;
        });

    private static async Task NoticeDisappears(MainWindow window)
    {
        var banner = ViewerUi.Control<Border>(window, "StatusBanner");
        var elapsed = Stopwatch.StartNew();
        Assert.True(banner.IsVisible);
        await Task.Delay(2200);
        Assert.True(banner.IsVisible); // retain enough time to read the notice
        await ViewerUi.Until(() => !banner.IsVisible);
        Assert.InRange(elapsed.Elapsed.TotalSeconds, 2.7, 5.0);
    }

    private static T Find<T>(Window dialog, string name) where T : Control
        => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static async Task<Window> Dialog(MainWindow window)
    {
        await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
        await ViewerUi.Settle();
        return window.OwnedWindows[0];
    }
}
