using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

// B-63: mouse side buttons, end-of-list notice, idle full-screen pointer, slideshow display wake, pasted files, path copy.
public sealed class ViewerControlsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-controls-").FullName;

    public ViewerControlsTests()
    {
        foreach (var name in new[] { "a.bmp", "b.bmp", "c.bmp" }) File.Copy(ViewerUi.Fixture("pillow.bmp"), At(name));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
    private string At(string name) => Path.Combine(_folder, name);
    private static TextBlock Position(MainWindow window) => ViewerUi.Control<TextBlock>(window, "PositionInfo");
    private static string? Notice(MainWindow window)
        => ViewerUi.Control<Border>(window, "StatusBanner").IsVisible ? ViewerUi.Control<TextBlock>(window, "StatusText").Text : null;

    private async Task<MainWindow> ShowAsync(string name, string position)
    {
        var window = ViewerUi.Show();
        await ViewerUi.Open(window, At(name));
        await ViewerUi.Until(() => Position(window).Text == position);
        return window;
    }

    [Fact]
    public Task SideButtonsStepAndTheEndOfTheListIsReported()
        => ViewerUi.Run(async () =>
        {
            var window = await ShowAsync("a.bmp", "[1/3]");
            try
            {
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                void Side(RawPointerEventType down, RawPointerEventType up)
                { ViewerUi.PointerInput(host, down); ViewerUi.PointerInput(host, up); }
                Side(RawPointerEventType.XButton2Down, RawPointerEventType.XButton2Up);
                await ViewerUi.Until(() => Position(window).Text == "[2/3]" && ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null);
                Assert.Null(Notice(window));
                Side(RawPointerEventType.XButton1Down, RawPointerEventType.XButton1Up);
                await ViewerUi.Until(() => Position(window).Text == "[1/3]" && ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null);

                Side(RawPointerEventType.XButton1Down, RawPointerEventType.XButton1Up);
                Assert.Equal(L.T("nav.atFirst"), Notice(window));
                ViewerUi.Key(window, Key.End);
                await ViewerUi.Until(() => Position(window).Text == "[3/3]" && ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null);
                Assert.Null(Notice(window));
                foreach (var key in new[] { Key.Right, Key.End })
                {
                    ViewerUi.Key(window, key);
                    Assert.Equal(L.T("nav.atLast"), Notice(window));
                    typeof(MainWindow).GetMethod("HideStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                }
                ViewerUi.Wheel(host, -1);
                Assert.Equal(L.T("nav.atLast"), Notice(window));
                Assert.Equal("[3/3]", Position(window).Text);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task IdlePointerHidesInFullScreenAndReturnsWithMovement()
        => ViewerUi.Run(async () =>
        {
            var window = await ShowAsync("a.bmp", "[1/3]");
            try
            {
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                bool Hidden() => ViewerUi.Field<bool>(window, "_cursorHidden");
                window.HideIdleCursor();
                Assert.False(Hidden());
                ViewerUi.Key(window, Key.F);
                await ViewerUi.Until(() => window.WindowState == WindowState.FullScreen);
                await ViewerUi.Settle(); // the full-screen layout must be the scene that the pointer hits
                var rest = new Point(host.Bounds.Width / 2, host.Bounds.Height / 2);
                ViewerUi.PointerInput(host, RawPointerEventType.Move, position: rest);
                window.HideIdleCursor();
                Assert.True(Hidden());
                Assert.Same(host.Cursor, ViewerUi.Control<Image>(window, "Viewer").Cursor);
                // The system repeats a move without movement; only a new place shows the pointer.
                ViewerUi.PointerInput(host, RawPointerEventType.Move, position: rest);
                Assert.True(Hidden());
                ViewerUi.PointerInput(host, RawPointerEventType.Move, position: rest + new Point(30, 0));
                Assert.False(Hidden());
                Assert.True(ViewerUi.Field<DispatcherTimer>(window, "_cursorIdle").IsEnabled);
                window.HideIdleCursor();
                ViewerUi.Key(window, Key.Escape);
                await ViewerUi.Until(() => window.WindowState != WindowState.FullScreen);
                Assert.False(Hidden());
                Assert.False(ViewerUi.Field<DispatcherTimer>(window, "_cursorIdle").IsEnabled);
                Assert.Equal(Cursor.Default, host.Cursor);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task OnlyAPlayingSlideshowKeepsTheDisplayAwake()
        => ViewerUi.Run(async () =>
        {
            var keep = DisplayWake.Keep;
            var calls = new List<bool>();
            DisplayWake.Keep = calls.Add;
            var window = await ShowAsync("a.bmp", "[1/3]");
            try
            {
                Assert.Empty(calls);
                await window.Actions.ExecuteAsync("view.slideshow");
                Assert.Equal([true], calls);
                await window.Actions.ExecuteAsync("view.slideshowPause");
                await window.Actions.ExecuteAsync("view.slideshowPause");
                Assert.Equal([true, false, true], calls);
                await window.Actions.ExecuteAsync("view.slideshowStop");
                await window.Actions.ExecuteAsync("view.slideshow");
                Assert.Equal([true, false, true, false, true], calls);
                window.Close();
                Assert.Equal([true, false, true, false, true, false], calls);
            }
            finally { window.Close(); DisplayWake.Keep = keep; }
            return 0;
        });

    [Fact]
    public Task CopiedFilesOpenInPlaceAndTheShownPathCanBeCopied()
        => ViewerUi.Run(async () =>
        {
            if (ViewerUi.NativeDesktop) return 0; // The real clipboard belongs to the user.
            var window = ViewerUi.Show();
            try
            {
                Assert.False(window.Actions.CanExecute("file.copyPath"));
                async Task Copy(params string[] names)
                {
                    var items = new List<IStorageItem>();
                    foreach (var name in names)
                        items.Add(Directory.Exists(At(name)) ? (await window.StorageProvider.TryGetFolderFromPathAsync(At(name)))!
                            : (await window.StorageProvider.TryGetFileFromPathAsync(At(name)))!);
                    await window.Clipboard!.SetFilesAsync(items);
                }
                await Copy("b.bmp");
                await window.Actions.ExecuteAsync("file.pasteImage");
                await ViewerUi.Until(() => Position(window).Text == "[2/3]");
                Assert.Equal(At("b.bmp"), ViewerUi.Field<string>(window, "_shownPath"));
                Assert.True(window.Actions.CanExecute("file.rename")); // the file itself, not a temporary copy

                await Copy("c.bmp", "a.bmp");
                await window.Actions.ExecuteAsync("file.pasteImage");
                await ViewerUi.Until(() => Position(window).Text == "[2/2]");

                await window.Actions.ExecuteAsync("file.copyPath");
                Assert.Equal(ViewerUi.Field<string>(window, "_shownPath"), await window.Clipboard!.TryGetTextAsync());
                Assert.Equal(L.T("clipboard.copied"), Notice(window));
                await window.Actions.ExecuteAsync("file.pasteImage"); // text only
                Assert.Equal(L.T("files.noClipboardImage"), Notice(window));
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public void WindowsReceivesAndReleasesTheDisplayRequest()
    {
        if (!OperatingSystem.IsWindows()) return;
        const uint Continuous = 0x80000000, System = 0x1, Display = 0x2;
        // The call answers with the state this thread had before, so it reads back what the app requested.
        SetThreadExecutionState(Continuous);
        DisplayWake.Keep(true);
        Assert.Equal(Continuous | System | Display, SetThreadExecutionState(Continuous | System | Display));
        DisplayWake.Keep(false);
        Assert.Equal(Continuous, SetThreadExecutionState(Continuous));
    }

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint state);
}
