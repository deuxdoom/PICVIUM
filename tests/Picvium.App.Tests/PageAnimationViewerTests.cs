using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Picvium.Core.Viewing;
using Picvium.Core.Commands;
using Picvium.Imaging;

namespace Picvium.App.Tests;

public sealed class PageAnimationViewerTests
{
    [Theory]
    [InlineData("pillow-3page.tif", 3, false)]
    [InlineData("hand.dcx", 2, false)]
    [InlineData("hand-3size.ico", 3, true)]
    [InlineData("hand-3size.cur", 3, true)]
    public Task PageButtonsMenusAndKeysSelectTheActualPageAndRespectBounds(string name, int count, bool icon)
        => ViewerUi.Run(async () =>
        {
            var path = ViewerUi.Fixture(name);
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var window = ViewerUi.Show(toolbar: ToolbarLayout.DefaultIdsV8);
            try
            {
                await ViewerUi.Open(window, path);
                var position = ViewerUi.Control<TextBlock>(window, "PagePosition");
                var previous = ViewerUi.Control<Button>(window, "PreviousPageButton");
                var next = ViewerUi.Control<Button>(window, "NextPageButton");
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                Assert.Equal(icon ? "2 / 3" : $"1 / {count}", position.Text);
                Assert.Equal(icon, previous.IsEnabled);
                Assert.Equal((icon ? 48 : 64) / window.RenderScaling, viewer.Width);
                await ViewerUi.Settle();
                ViewerUi.Click(next);
                await ViewerUi.Until(() => position.Text == (icon ? "3 / 3" : $"2 / {count}"));
                Assert.Equal(icon ? [255, 0, 0, 255] : new byte[] { 200, 120, 40, 255 },
                    ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(viewer.Source), 2, 2));
                if (!icon && count == 3)
                {
                    // Actual menu item pointer path uses the same action as the toolbar button.
                    var view = ViewerUi.Control<MenuItem>(window, "ViewMenu");
                    ViewerUi.Click(view);
                    Assert.True(view.IsSubMenuOpen);
                    await ViewerUi.Settle();
                    ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "NextPageMenu"));
                    await ViewerUi.Until(() => position.Text == "3 / 3");
                    Assert.Equal(new byte[] { 40, 120, 200, 255 }, ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(viewer.Source), 2, 2));
                }
                Assert.False(next.IsEnabled);
                Assert.False(ViewerUi.Control<MenuItem>(window, "NextPageMenu").IsEnabled);
                ViewerUi.Key(window, Key.PageDown);
                Assert.Equal($"{count} / {count}", position.Text);
                ViewerUi.Key(window, Key.PageUp);
                await ViewerUi.Until(() => position.Text == $"{count - 1} / {count}");
                if (count == 3)
                {
                    ViewerUi.Click(previous);
                    await ViewerUi.Until(() => position.Text == "1 / 3");
                }
                Assert.False(previous.IsEnabled);
                Assert.False(ViewerUi.Control<MenuItem>(window, "PreviousPageMenu").IsEnabled);
                await ViewerUi.Until(() => ViewerUi.Control<TextBlock>(window, "PositionInfo").Text
                    == $"{ViewerUi.FilePosition(path)} · 페이지 1/{count}");
                if (icon) Assert.Equal(16 / window.RenderScaling, viewer.Width);
                ViewerUi.SaveFrame(window, name.Replace('.', '-') + "-page1");
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
            }
            finally { window.Close(); }
            return 0;
        });

    [Theory]
    [InlineData("anim-sequence.ani", 4)]
    [InlineData("anim-natural.ani", 3)]
    public Task AniFramesFollowTheirOrderAndTimingPauseResumeAndRelease(string name, int count)
        => ViewerUi.Run(async () =>
        {
            var path = ViewerUi.Fixture(name);
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var window = ViewerUi.Show(toolbar: ToolbarLayout.DefaultIdsV8);
            try
            {
                await ViewerUi.Open(window, path);
                var viewer = ViewerUi.Control<Image>(window, "Viewer");
                var button = ViewerUi.Control<Button>(window, "PlayPauseButton");
                var playback = ViewerUi.Field<AnimationPlayback>(window, "_playback");
                var animation = ViewerUi.Field<DecodedAnimation>(window, "_animation");
                Assert.Equal(count, animation.FrameCount);
                Assert.Equal(32 / window.RenderScaling, viewer.Width);
                Assert.True(button.IsVisible);
                Assert.False(ViewerUi.Control<StackPanel>(window, "PageControls").IsVisible);
                var watch = Stopwatch.StartNew();
                var transitions = new List<double>();
                byte[][] colors = [[255, 0, 0, 255], [0, 255, 0, 255], [0, 0, 255, 255], [0, 255, 0, 255]];
                int[] delays = count == 4 ? [100, 200, 100, 500] : [200, 200, 200];
                for (var index = 0; index < count; index++)
                {
                    await ViewerUi.Until(() => playback.FrameIndex == index);
                    Assert.Equal(colors[index], ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(viewer.Source), 8, 8));
                    transitions.Add(watch.Elapsed.TotalMilliseconds);
                    await ViewerUi.Until(() => playback.FrameIndex != index);
                }
                transitions.Add(watch.Elapsed.TotalMilliseconds);
                for (var index = 0; index < count; index++)
                    Assert.InRange(transitions[index + 1] - transitions[index], delays[index] - 45, delays[index] + 45);
                ViewerUi.Click(button);
                Assert.Equal("재생", AutomationProperties.GetName(button));
                var paused = playback.FrameIndex;
                await Task.Delay(250);
                Assert.Equal(paused, playback.FrameIndex);
                ViewerUi.Key(window, Key.P);
                Assert.Equal("일시정지", AutomationProperties.GetName(button));
                await ViewerUi.Until(() => playback.FrameIndex != paused);
                var view = ViewerUi.Control<MenuItem>(window, "ViewMenu");
                ViewerUi.Click(view);
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "PlayPauseMenu"));
                Assert.Equal("재생", AutomationProperties.GetName(button));
                ViewerUi.SaveFrame(window, name.Replace('.', '-') + "-paused");
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                Assert.False(button.IsVisible);
                Assert.False(ViewerUi.Control<MenuItem>(window, "PlayPauseMenu").IsVisible);
                Assert.False(ViewerUi.Control<Separator>(window, "MediaSeparator").IsVisible);
                var destination = Marshal.AllocHGlobal(32 * 32 * 4);
                try { Assert.Throws<ObjectDisposedException>(() => animation.CopyFrameTo(0, destination, 32 * 4)); }
                finally { Marshal.FreeHGlobal(destination); }
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
            }
            finally { window.Close(); }
            return 0;
        });
}
