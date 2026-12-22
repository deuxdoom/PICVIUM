using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Picvium.App.Tests;

// T1-02 folder navigation through the real MainWindow: keys, toolbar buttons and the Go menu.
public sealed class NavigationViewerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-navigation-").FullName;

    public NavigationViewerTests()
    {
        // Natural order: img1 (64x48 BMP), img2 (ICO, 3 entries), img3 (damaged PNG), img10 (32x24 PICT).
        File.Copy(ViewerUi.Fixture("pillow.bmp"), Path("img1.bmp"));
        File.Copy(ViewerUi.Fixture("hand-3size.ico"), Path("img2.ico"));
        File.WriteAllBytes(Path("img3.png"), File.ReadAllBytes(ViewerUi.Fixture("anim-blend.png"))[..60]);
        File.Copy(ViewerUi.Fixture("hand.pict"), Path("img10.pict"));
        File.WriteAllText(Path("notes.txt"), "not an image");
        File.Copy(ViewerUi.Fixture("pillow.bmp"), Path("img4.bmp"));
        if (OperatingSystem.IsWindows())
            File.SetAttributes(Path("img4.bmp"), FileAttributes.Hidden);
        else
            File.Delete(Path("img4.bmp"));
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_folder))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public Task KeysButtonsAndMenuStepThroughTheFolderInNaturalOrder()
        => ViewerUi.Run(async () =>
        {
            var hashes = Directory.EnumerateFiles(_folder).ToDictionary(f => f, f => SHA256.HashData(File.ReadAllBytes(f)));
            var window = ViewerUi.Show();
            try
            {
                var position = ViewerUi.Control<TextBlock>(window, "PositionInfo");
                var dimensions = ViewerUi.Control<TextBlock>(window, "DimensionsInfo");
                var previous = ViewerUi.Control<Button>(window, "PreviousImageButton");
                var next = ViewerUi.Control<Button>(window, "NextImageButton");
                Assert.False(previous.IsEnabled);
                Assert.False(next.IsEnabled);

                await ViewerUi.Open(window, Path("img2.ico"));
                await ViewerUi.Until(() => position.Text == "[2/4] · 페이지 2/3");
                Assert.True(previous.IsEnabled);
                Assert.True(next.IsEnabled);
                Assert.True(ViewerUi.Control<MenuItem>(window, "FirstImageMenu").IsEnabled);

                // A damaged file reached by navigation is shown as such, and stepping goes on from it.
                ViewerUi.Key(window, Key.Right);
                await ViewerUi.Until(() => position.Text == "[3/4]");
                Assert.Equal("표시할 수 없음", dimensions.Text);
                Assert.False(ViewerUi.Control<Image>(window, "Viewer").IsVisible);
                Assert.True(ViewerUi.Control<Border>(window, "StatusBanner").IsVisible);
                Assert.Equal("img3.png", ViewerUi.Control<TextBlock>(window, "InformationFileName").Text);
                Assert.False(ViewerUi.Control<StackPanel>(window, "PageControls").IsVisible);

                ViewerUi.Key(window, Key.Space);
                await ViewerUi.Until(() => position.Text == "[4/4]");
                Assert.StartsWith("32 × 24", dimensions.Text);
                Assert.True(ViewerUi.Control<Image>(window, "Viewer").IsVisible);
                Assert.False(next.IsEnabled);
                Assert.False(ViewerUi.Control<MenuItem>(window, "LastImageMenu").IsEnabled);
                ViewerUi.Key(window, Key.Right); // no wrap-around
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("[4/4]", position.Text);

                ViewerUi.Key(window, Key.Home);
                await ViewerUi.Until(() => position.Text == "[1/4]");
                Assert.StartsWith("64 × 48", dimensions.Text);
                Assert.False(previous.IsEnabled);

                await ViewerUi.Settle();
                ViewerUi.Click(next);
                await ViewerUi.Until(() => position.Text == "[2/4] · 페이지 2/3");

                var go = ViewerUi.Control<MenuItem>(window, "GoMenu");
                await ViewerUi.Settle();
                ViewerUi.Click(go);
                Assert.True(go.IsSubMenuOpen);
                // While a menu is open, the arrow keys belong to the menu.
                ViewerUi.Key(window, Key.Right);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("[2/4] · 페이지 2/3", position.Text);
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "LastImageMenu"));
                await ViewerUi.Until(() => position.Text == "[4/4]");

                ViewerUi.Key(window, Key.Back);
                await ViewerUi.Until(() => position.Text == "[3/4]");
                // Space on a focused button presses the button, it is not "next image".
                next.Focus();
                ViewerUi.Key(window, Key.Space);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("[3/4]", position.Text);
                window.Focus();

                // A file deleted after the listing is dropped instead of breaking navigation.
                File.SetAttributes(Path("img1.bmp"), FileAttributes.Normal);
                hashes.Remove(Path("img1.bmp"));
                File.Delete(Path("img1.bmp"));
                ViewerUi.Key(window, Key.Home);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "StatusText").Text?.Contains("목록에서 뺐습니다") == true);
                Assert.Equal("[2/3]", position.Text);

                var openFolder = typeof(MainWindow).GetMethod("OpenFolderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await (Task)openFolder.Invoke(window, [_folder])!;
                await ViewerUi.Until(() => position.Text == "[1/3] · 페이지 2/3");
                Assert.Equal("img2.ico", ViewerUi.Control<TextBlock>(window, "InformationFileName").Text);
                ViewerUi.SaveFrame(window, "navigation-folder");

                // F5 decodes the file again and lists the folder again: a new file appears in the count.
                File.Copy(ViewerUi.Fixture("pillow.bmp"), Path("img0.bmp"));
                hashes[Path("img0.bmp")] = SHA256.HashData(File.ReadAllBytes(Path("img0.bmp")));
                Assert.True(ViewerUi.Control<MenuItem>(window, "ReloadMenu").IsEnabled);
                ViewerUi.Key(window, Key.F5);
                await ViewerUi.Until(() => position.Text == "[2/4] · 페이지 2/3");

                foreach (var (file, hash) in hashes)
                    Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(file)));

                // Esc closes the viewer (an open menu would take it first).
                var closed = false;
                window.Closed += (_, _) => closed = true;
                ViewerUi.Key(window, Key.Escape);
                Assert.True(closed);
            }
            finally { window.Close(); }
            return 0;
        });

    private string Path(string name) => System.IO.Path.Combine(_folder, name);
}
