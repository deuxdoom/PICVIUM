using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Imaging;
using Picvium.Core.Settings;
using Picvium.Core.Viewing;
using Picvium.Imaging;

namespace Picvium.App.Tests;

public sealed class ViewerWorkflowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-view-workflow-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);
    private string Copy(string name, string fixture = "pillow.bmp")
    {
        var path = Path.Combine(_root, name);
        File.Copy(ViewerUi.Fixture(fixture), path);
        return path;
    }

    private static void Apply(MainWindow window, ViewerSettings settings)
    {
        var current = ViewerUi.Field<PicviumSettings>(window, "_preferences");
        typeof(MainWindow).GetMethod("ApplyPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [current with { Viewer = settings }]);
    }

    private static ImageFolder? Folder(MainWindow window) => ViewerUi.Field<ImageFolder?>(window, "_folder");
    private static string? Shown(MainWindow window) => ViewerUi.Field<string?>(window, "_shownPath");
    private static bool Idle(MainWindow window) => ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null
        && ViewerUi.Field<CancellationTokenSource?>(window, "_folderRequest") is null;

    [Fact]
    public Task CancelAndFailedDirectOpenKeepDroppedListAndDiscardRestoresSourcePixels()
        => ViewerUi.Run(async () =>
        {
            var first = Copy("a.bmp"); var second = Copy("b.bmp"); Copy("extra.bmp");
            var missing = Path.Combine(_root, "missing.bmp");
            var window = ViewerUi.Show();
            try
            {
                await window.OpenSelectionAsync([first, second]);
                Assert.True(await window.Actions.ExecuteAsync("edit.rotateCw"));
                Assert.Equal(new ImagePixelSize(48, 64), ViewerUi.Field<ImagePixelSize>(window, "_imageSize"));
                foreach (var choice in new[] { 2, 1 })
                {
                    var opening = ViewerUi.Open(window, missing);
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                    window.OwnedWindows.Single().Close(choice);
                    await opening;
                    Assert.Equal(first, Shown(window));
                    Assert.Equal(new[] { first, second }, ViewerUi.Field<string[]>(window, "_selectionPaths"));
                    Assert.Equal(2, Folder(window)!.Count);
                    Assert.Equal(choice == 2, ViewerUi.Control<Border>(window, "QuickEditHost").IsVisible);
                }
                Assert.Equal(new ImagePixelSize(64, 48), ViewerUi.Field<ImagePixelSize>(window, "_imageSize"));
                Assert.Equal(new PixelSize(64, 48), Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(window, "Viewer").Source).PixelSize);
                await ViewerUi.Open(window, first);
                await ViewerUi.Until(() => Idle(window) && Folder(window)?.Count == 3);
                Assert.Null(ViewerUi.Field<string[]?>(window, "_selectionPaths"));
                Assert.Equal(_root, ViewerUi.Field<string>(window, "_watchedFolder"));
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                await ViewerQuickEditTests.Discard(window);
                window.Close();
            }
            return 0;
        });

    [Fact]
    public Task DroppedListSortRefreshRenameAndMissingSiblingPreservePageAndZoom()
        => ViewerUi.Run(async () =>
        {
            var first = Copy("a.tif", "pillow-3page.tif"); var other = Copy("b.bmp"); Copy("extra.bmp");
            var renamed = Path.Combine(_root, "moved.tif");
            var window = ViewerUi.Show();
            try
            {
                await window.OpenSelectionAsync([first, other]);
                Apply(window, new ViewerSettings { Descending = true, Wrap = true });
                await ViewerUi.Until(() => Idle(window) && Folder(window)?.Wrap == true);
                Assert.Equal(new[] { other, first }, Folder(window)!.Paths);
                Assert.Null(ViewerUi.Field<string?>(window, "_watchedFolder"));
                await window.Actions.ExecuteAsync("view.nextPage");
                await ViewerUi.Until(() => Idle(window) && ViewerUi.Field<int>(window, "_pageIndex") == 1);
                await window.Actions.ExecuteAsync("view.zoomIn");
                var zoom = ViewerUi.Field<double>(window, "_zoom");
                Assert.True(zoom > 1);
                await window.Actions.ExecuteAsync("file.reload");
                Assert.Equal(1, ViewerUi.Field<int>(window, "_pageIndex"));
                Assert.Equal(zoom, ViewerUi.Field<double>(window, "_zoom"), 6);
                await window.TransferFileAsync(first, renamed, true);
                Assert.Equal(renamed, Shown(window));
                Assert.Equal(1, ViewerUi.Field<int>(window, "_pageIndex"));
                Assert.Equal(zoom, ViewerUi.Field<double>(window, "_zoom"), 6);
                Assert.DoesNotContain(first, ViewerUi.Field<PicviumSettings>(window, "_preferences").History.Files);
                File.Delete(other);
                await window.Actions.ExecuteAsync("file.reload");
                Assert.Equal(renamed, Assert.Single(Folder(window)!.Paths));
                Assert.Equal(1, ViewerUi.Field<int>(window, "_pageIndex"));
                Assert.Equal(zoom, ViewerUi.Field<double>(window, "_zoom"), 6);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task BrokenImageKeepsFilmstripAndClearsOldPixelReadout()
        => ViewerUi.Run(async () =>
        {
            var first = Copy("a.bmp"); var broken = Path.Combine(_root, "b.png"); var last = Copy("c.bmp");
            File.WriteAllBytes(broken, [137, 80, 78, 71, 1, 2, 3]);
            var window = ViewerUi.Show();
            try
            {
                await window.OpenSelectionAsync([first, broken, last]);
                await window.Actions.ExecuteAsync("view.thumbnails");
                await window.Actions.ExecuteAsync("view.pixelInspector");
                await ViewerUi.Settle();
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var inspector = ViewerUi.Control<Border>(window, "PixelInspector");
                window.UpdatePixelInspector(new Point(host.Bounds.Width / 2, host.Bounds.Height / 2));
                Assert.True(inspector.IsVisible);
                var list = ViewerUi.Control<ListBox>(window, "ThumbnailList");
                list.SelectedIndex = 1;
                await ViewerUi.Until(() => Idle(window) && Shown(window) == broken);
                Assert.False(inspector.IsVisible);
                Assert.True(ViewerUi.Control<Border>(window, "ThumbnailStrip").IsVisible);
                Assert.Equal(1, list.SelectedIndex);
                list.SelectedIndex = 2;
                await ViewerUi.Until(() => Idle(window) && Shown(window) == last);
                Assert.Equal(2, list.SelectedIndex);
                Assert.False(inspector.IsVisible);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task PastedImageSurvivesClosingQuickEditAndSortDoesNotEnumerateItsTemporaryFolder()
        => ViewerUi.Run(async () =>
        {
            if (ViewerUi.NativeDesktop) return 0;
            var window = ViewerUi.Show();
            try
            {
                var first = Copy("first.bmp");
                await ViewerUi.Open(window, first);
                await window.Actions.ExecuteAsync("edit.copyImage");
                await window.Actions.ExecuteAsync("edit.mosaic");
                Assert.True(await window.Actions.ExecuteAsync("file.pasteImage"));
                var temporary = Shown(window);
                Assert.NotEqual(first, temporary);
                Assert.True(File.Exists(temporary));
                Apply(window, new ViewerSettings { Descending = true });
                await ViewerUi.Until(() => Idle(window));
                Assert.Null(Folder(window));
                Assert.Null(ViewerUi.Field<string?>(window, "_watchedFolder"));
                Assert.False(window.Actions.CanExecute("file.rename"));
                await ViewerUi.Open(window, first);
                await ViewerUi.Until(() => !File.Exists(temporary));
            }
            finally { await ViewerQuickEditTests.Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task ComparisonUsesViewerZoomKeysAndReportsOpenFailures()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show();
            var comparison = new CompareWindow([Copy("ok.bmp"), Path.Combine(_root, "missing.png")]);
            try
            {
                comparison.Show(owner);
                var failure = L.F("status.openFailed", "missing.png");
                await ViewerUi.Until(() => comparison.LoadedCount == 1
                    && comparison.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == failure));
                ViewerUi.Key(comparison, Key.OemPlus, KeyModifiers.Shift);
                Assert.Equal(1.25, comparison.ZoomFactor, 6);
                ViewerUi.Key(comparison, Key.Subtract);
                Assert.Equal(1, comparison.ZoomFactor, 6);
                comparison.SetView(3, new(.2, .8));
                ViewerUi.Key(comparison, Key.D0);
                Assert.Equal(1, comparison.ZoomFactor);
                Assert.Equal(new Point(.5, .5), comparison.Center);
            }
            finally { comparison.Close(); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task RepeatedFrameCommandsAdvanceTheRequestedFrameWhileStreamingIsPending()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            var frames = new DelayedFrames();
            try
            {
                await ViewerUi.Open(window, Copy("first.bmp"));
                typeof(MainWindow).GetMethod("StartAnimation", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window, [frames, "stream", new byte[16]]);
                Assert.True(await window.Actions.ExecuteAsync("animation.nextFrame"));
                Assert.True(await window.Actions.ExecuteAsync("animation.nextFrame"));
                Assert.False(window.Actions.CanExecute("animation.nextFrame"));
                Assert.Equal(0, ViewerUi.Field<int>(window, "_displayedAnimationFrame"));
                Assert.Equal(2, ViewerUi.Field<AnimationPlayback>(window, "_playback").FrameIndex);
                Assert.True(await window.Actions.ExecuteAsync("animation.previousFrame"));
                frames.Release();
                await ViewerUi.Until(() => ViewerUi.Field<int>(window, "_displayedAnimationFrame") == 1);
                Assert.Equal(1, ViewerUi.Field<AnimationPlayback>(window, "_playback").FrameIndex);
                Assert.False(ViewerUi.Field<bool>(window, "_playPauseShowsPause"));
            }
            finally { frames.Release(); window.Close(); }
            return 0;
        });

    private sealed class DelayedFrames : IAnimationSource
    {
        private readonly ManualResetEventSlim _release = new(false);
        public ImageFileFormat Format => ImageFileFormat.Gif;
        public ImagePixelSize Size => new(2, 2);
        public int FrameCount => 3;
        public int PlayCount => 0;
        public bool IsTruncated => false;
        public bool IsStreaming => true;
        public IReadOnlyList<TimeSpan> Delays { get; } = Enumerable.Repeat(TimeSpan.FromSeconds(30), 3).ToArray();
        public void Release() => _release.Set();
        public byte[] ReadFrame(int index, CancellationToken token)
        {
            _release.Wait(token);
            token.ThrowIfCancellationRequested();
            return Enumerable.Repeat((byte)index, 16).ToArray();
        }
        public void CopyFrameTo(int index, nint destination, int rowBytes) => throw new NotSupportedException();
        public void ApplyDisplayProfile(byte[]? profile, CancellationToken token) => throw new NotSupportedException();
        public void Dispose() => _release.Dispose();
    }
}
