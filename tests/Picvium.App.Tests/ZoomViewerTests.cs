using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Picvium.Core.Viewing;

namespace Picvium.App.Tests;

// T1-03 zoom, pan, wheel, smoothing and full screen through the real MainWindow.
public sealed class ZoomViewerTests
{
    [Fact]
    public Task ImageCursorsFollowClickableZoomPanPressReleaseCaptureLossAndNewImages()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            try
            {
                var image = ViewerUi.Control<Image>(window, "Viewer");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                await ViewerUi.Open(window, Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", "SAMPLE_01.jpg"));
                await ViewerUi.Settle();
                var cursors = ViewerUi.Field<ViewerCursors>(window, "_viewerCursors");
                Assert.Same(cursors.ZoomIn, image.Cursor);
                Assert.Same(Cursor.Default, host.Cursor); // Empty margins retain their normal pointer.
                ViewerUi.Click(host);
                Assert.Same(cursors.OpenHand, image.Cursor);
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton);
                Assert.Same(cursors.ClosedHand, image.Cursor);
                var at = new Avalonia.Point(host.Bounds.Width / 2 - 90, host.Bounds.Height / 2 - 60);
                ViewerUi.PointerInput(host, RawPointerEventType.Move, RawInputModifiers.LeftMouseButton, at);
                Assert.Same(cursors.ClosedHand, image.Cursor);
                Assert.NotEqual(0, Assert.IsType<TranslateTransform>(image.RenderTransform).X);
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonUp, position: at);
                Assert.Same(cursors.OpenHand, image.Cursor);
                Assert.Equal("100%", ViewerUi.Control<TextBlock>(window, "ZoomInfo").Text);
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton);
                ViewerUi.Field<IPointer>(window, "_panPointer").Capture(null);
                Assert.Same(cursors.OpenHand, image.Cursor);
                Assert.Null(ViewerUi.Field<object?>(window, "_dragStart"));
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonUp);
                ViewerUi.SaveFrame(window, "viewer-pan-cursor-restored");
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                Assert.Same(Cursor.Default, image.Cursor); // Already 1:1 and too small to pan.
                var report = Environment.GetEnvironmentVariable("PICVIUM_UI_REPORT_DIRECTORY");
                if (report is not null)
                    foreach (var shape in Enum.GetValues<ViewerCursors.Shape>())
                    {
                        using var bitmap = ViewerCursors.Render(shape, window.RenderScaling);
                        bitmap.Save(Path.Combine(report, "cursor-" + shape + ".png"), PngBitmapEncoderOptions.Default);
                    }
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact(Explicit = true)]
    public Task NativePanReleasesTheClosedHandWhenTheWindowDeactivates()
        => ViewerUi.Run(async () =>
        {
            Assert.True(ViewerUi.NativeDesktop);
            var window = ViewerUi.Show();
            var other = new Window { Width = 320, Height = 200, Title = "Picvium pan activation verification" };
            try
            {
                await ViewerUi.Open(window, Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", "SAMPLE_01.jpg"));
                ViewerUi.Key(window, Key.D1); await ViewerUi.Settle();
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var image = ViewerUi.Control<Image>(window, "Viewer");
                var cursors = ViewerUi.Field<ViewerCursors>(window, "_viewerCursors");
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton);
                Assert.Same(cursors.ClosedHand, image.Cursor);
                other.Show(); other.Activate();
                await ViewerUi.Until(() => other.IsActive && !window.IsActive);
                Assert.Same(cursors.OpenHand, image.Cursor);
                Assert.Null(ViewerUi.Field<object?>(window, "_dragStart"));
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonUp);
            }
            finally { other.Close(); window.Close(); }
            return 0;
        });

    [Fact]
    public Task ZoomKeysButtonsClickPanAndWheel()
        => ViewerUi.Run(async () =>
        {
            var path = Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", "SAMPLE_01.jpg"); // 4912 x 3264
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var window = ViewerUi.Show(1200, 800);
            try
            {
                // The empty start screen offers no right-click menu, from the canvas or the information bar.
                await ViewerUi.Settle();
                ViewerUi.RightClick(ViewerUi.Control<Border>(window, "ViewerHost"));
                await ViewerUi.Settle();
                Assert.False(ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu").IsOpen);
                ViewerUi.Control<Border>(window, "ImageInformationBar").RaiseEvent(new ContextRequestedEventArgs());
                await ViewerUi.Settle();
                Assert.False(ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu").IsOpen);
                await ViewerUi.Open(window, path);
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var zoom = ViewerUi.Control<TextBlock>(window, "ZoomInfo");
                var scaling = window.RenderScaling;
                var fit = ViewFit.FitZoom(new(4912, 3264), new(host.Bounds.Width, host.Bounds.Height), scaling, false);
                Assert.Equal(ImageInfoText.Zoom(fit), zoom.Text);
                Assert.False(ViewerUi.Control<Button>(window, "FitButton").IsEnabled);
                Assert.True(ViewerUi.Control<Button>(window, "ActualSizeButton").IsEnabled);
                // Default mode below 1:1 smooths; "부드럽게" is off.
                Assert.Equal(BitmapInterpolationMode.MediumQuality, RenderOptions.GetBitmapInterpolationMode(viewer));

                ViewerUi.Key(window, Key.D1);
                Assert.Equal("100%", zoom.Text);
                Assert.Equal(4912 / scaling, viewer.Width, 3);
                Assert.Equal(BitmapInterpolationMode.None, RenderOptions.GetBitmapInterpolationMode(viewer)); // crisp pixels
                ViewerUi.Key(window, Key.OemPlus);
                Assert.Equal("125%", zoom.Text);
                ViewerUi.Key(window, Key.Subtract);
                Assert.Equal("100%", zoom.Text);
                ViewerUi.Key(window, Key.OemMinus, KeyModifiers.Control);
                Assert.Equal("75%", zoom.Text);
                ViewerUi.Key(window, Key.D0);
                Assert.Equal(ImageInfoText.Zoom(fit), zoom.Text);

                // A click toggles fit <-> 1:1; a drag pans, and stops at the image edges.
                await ViewerUi.Settle();
                ViewerUi.Click(host);
                Assert.Equal("100%", zoom.Text);
                var transform = Assert.IsType<TranslateTransform>(viewer.RenderTransform);
                Assert.Equal(0, transform.X, 3);
                ViewerUi.Drag(host, new(-200, -120));
                Assert.Equal(-200, transform.X, 3);
                Assert.Equal(-120, transform.Y, 3);
                Assert.Equal("100%", zoom.Text); // a drag is not a click
                ViewerUi.Drag(host, new(-100000, 100000));
                Assert.Equal(-(viewer.Width - host.Bounds.Width) / 2, transform.X, 3);
                Assert.Equal((viewer.Height - host.Bounds.Height) / 2, transform.Y, 3);
                ViewerUi.Click(host);
                Assert.Equal(ImageInfoText.Zoom(fit), zoom.Text);
                Assert.Equal(0, transform.X, 3);

                // Right-click menu (ACDSee/FastStone essentials) runs the same commands as the menu bar.
                await ViewerUi.Settle();
                ViewerUi.RightClick(host);
                var context = ViewerUi.Control<ContextMenu>(window, "ViewerContextMenu");
                Assert.True(context.IsOpen);
                Assert.True(ViewerUi.Control<MenuItem>(window, "ContextZoomInMenu").IsEnabled);
                Assert.False(ViewerUi.Control<MenuItem>(window, "ContextFitMenu").IsEnabled);
                Assert.Null(window.FindControl<MenuItem>("ContextCopyImageMenu"));
                Assert.Null(window.FindControl<MenuItem>("ContextSmoothMenu"));
                Assert.Null(window.FindControl<MenuItem>("ContextDeleteMenu"));
                Assert.True(ViewerUi.Control<MenuItem>(window, "DeleteMenu").IsEnabled);
                ViewerUi.SavePopupOf(context, "zoom-context-menu");
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ContextZoomInMenu"));
                Assert.Equal(ImageInfoText.Zoom(ViewZoom.In(fit)), zoom.Text);
                Assert.False(context.IsOpen);
                ViewerUi.Key(window, Key.D0);

                // Ctrl+wheel zooms one step per notch; the plain wheel goes to the next file.
                ViewerUi.Wheel(host, 1, RawInputModifiers.Control);
                Assert.Equal(ImageInfoText.Zoom(ViewZoom.In(fit)), zoom.Text);
                ViewerUi.Wheel(host, -1, RawInputModifiers.Control);
                Assert.Equal(ImageInfoText.Zoom(ViewZoom.Out(ViewZoom.In(fit), fit)), zoom.Text);
                var position = ViewerUi.Control<TextBlock>(window, "PositionInfo");
                await ViewerUi.Until(() => position.Text == ViewerUi.FilePosition(path));
                ViewerUi.Wheel(host, -1);
                await ViewerUi.Until(() => position.Text != ViewerUi.FilePosition(path)
                    && ViewerUi.Control<TextBlock>(window, "InformationFileName").Text != "DSC08762.jpg");
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task SmoothFullScreenAndBars()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("hand.pict")); // 32 x 24: fit = 1:1
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var smooth = ViewerUi.Control<CheckBox>(window, "SmoothCheck");
                Assert.Equal(BitmapInterpolationMode.None, RenderOptions.GetBitmapInterpolationMode(viewer));
                await ViewerUi.Settle();
                ViewerUi.Click(smooth);
                Assert.True(smooth.IsChecked);
                Assert.True(ViewerUi.Control<MenuItem>(window, "SmoothMenu").IsChecked);
                Assert.Equal(BitmapInterpolationMode.HighQuality, RenderOptions.GetBitmapInterpolationMode(viewer));
                ViewerUi.Key(window, Key.OemPlus);
                Assert.Equal(BitmapInterpolationMode.HighQuality, RenderOptions.GetBitmapInterpolationMode(viewer));
                await ViewerUi.Settle();
                ViewerUi.Click(smooth);
                Assert.False(smooth.IsChecked);
                Assert.Equal(BitmapInterpolationMode.None, RenderOptions.GetBitmapInterpolationMode(viewer));

                // Tool bar / status bar switches (ACDSee: Ctrl+Shift+T / Ctrl+Shift+B).
                var toolbar = ViewerUi.Control<Border>(window, "ToolBarHost");
                var status = ViewerUi.Control<Border>(window, "ImageInformationBar");
                ViewerUi.Key(window, Key.T, KeyModifiers.Control | KeyModifiers.Shift);
                Assert.False(toolbar.IsVisible);
                Assert.False(ViewerUi.Control<MenuItem>(window, "ToolBarMenu").IsChecked);
                ViewerUi.Key(window, Key.B, KeyModifiers.Control | KeyModifiers.Shift);
                Assert.False(status.IsVisible);
                ViewerUi.Key(window, Key.T, KeyModifiers.Control | KeyModifiers.Shift);
                ViewerUi.Key(window, Key.B, KeyModifiers.Control | KeyModifiers.Shift);
                Assert.True(toolbar.IsVisible);
                Assert.True(status.IsVisible);

                // Full screen shows the image only; Esc leaves full screen first and only then closes.
                var closed = false;
                window.Closed += (_, _) => closed = true;
                ViewerUi.Key(window, Key.F);
                Assert.Equal(WindowState.FullScreen, window.WindowState);
                Assert.False(ViewerUi.Control<Border>(window, "TitleBar").IsVisible);
                Assert.False(ViewerUi.Control<Border>(window, "MenuBarHost").IsVisible);
                Assert.False(toolbar.IsVisible);
                Assert.False(status.IsVisible);
                ViewerUi.SaveFrame(window, "zoom-full-screen");
                ViewerUi.Key(window, Key.Escape);
                Assert.NotEqual(WindowState.FullScreen, window.WindowState);
                Assert.False(closed);
                Assert.True(ViewerUi.Control<Border>(window, "MenuBarHost").IsVisible);
                Assert.True(toolbar.IsVisible);
                ViewerUi.Key(window, Key.F11);
                Assert.Equal(WindowState.FullScreen, window.WindowState);
                ViewerUi.Key(window, Key.F11);
                Assert.NotEqual(WindowState.FullScreen, window.WindowState);
                Dispatcher.UIThread.RunJobs();

                var view = ViewerUi.Control<MenuItem>(window, "ViewMenu");
                await ViewerUi.Settle();
                ViewerUi.Click(view);
                Assert.True(view.IsSubMenuOpen);
                Dispatcher.UIThread.RunJobs();
                // Shortcut text as drawn in the menu (the platform formats OemPlus as "+", D0 as "0").
                foreach (var (item, gesture) in new[] { ("ZoomInMenu", "+"), ("ZoomOutMenu", "-"), ("FitMenu", "0"),
                    ("ActualSizeMenu", "1"), ("FullScreenMenu", "F"), ("ToolBarMenu", "Ctrl+Shift+T"), ("StatusBarMenu", "Ctrl+Shift+B") })
                {
                    var texts = ViewerUi.Control<MenuItem>(window, item).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text);
                    Assert.Contains(gesture, texts);
                }
                ViewerUi.SaveFrame(window, "zoom-view-menu");
                ViewerUi.SavePopup(view, "zoom-view-menu-popup");
                if (ViewerUi.NativeDesktop) await Task.Delay(300);
            }
            finally { window.Close(); }
            return 0;
        });
}

// T1-04 in the real window: a portrait EXIF orientation shows upright with swapped dimensions.
public sealed class OrientationViewerTests
{
    [Fact]
    public Task RotatedJpegIsShownUprightOnce()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("orient-6.jpg"));
                Assert.StartsWith("48 × 64", ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text);
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                Assert.Equal(48 / window.RenderScaling, viewer.Width, 3);
                Assert.Equal(64 / window.RenderScaling, viewer.Height, 3);
                var bitmap = Assert.IsAssignableFrom<Bitmap>(viewer.Source);
                var topLeft = ViewerUi.Pixel(bitmap, 12, 10);
                Assert.True(topLeft[2] > 200 && topLeft[0] < 40, $"top-left should be blue: {string.Join(",", topLeft)}");
                // Reloading must not rotate a second time.
                ViewerUi.Key(window, Key.F5);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "DimensionsInfo").Text?.StartsWith("48 × 64") == true
                    && !ReferenceEquals(viewer.Source, bitmap));
                Assert.Equal(64 / window.RenderScaling, viewer.Height, 3);
                ViewerUi.SaveFrame(window, "orientation-6");
            }
            finally { window.Close(); }
            return 0;
        });
}
