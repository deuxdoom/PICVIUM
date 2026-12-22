using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Settings;
using Picvium.Core.Viewing;

namespace Picvium.App.Tests;

public sealed class P1ViewerTests
{
    [Fact(Explicit = true)]
    public Task FinalNewFileDialogsFitAllNineLanguages()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(640, 600);
            try
            {
                foreach (var code in new[] { "ko", "en", "es", "ja", "zh-Hans", "zh-Hant", "fr", "it", "ru" })
                {
                    await LanguageService.ApplyAsync(code);
                    var file = FileTextDialog.ShowAsync(window, L.T("files.move"), L.T("files.destination"),
                        Path.GetDirectoryName(ViewerUi.Fixture("pillow.bmp"))!, [Path.GetDirectoryName(ViewerUi.Fixture("pillow.bmp"))!]);
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                    var dialog = window.OwnedWindows[0]; dialog.Width = 440;
                    await ViewerUi.Settle(); CheckDialog(dialog); ViewerUi.SaveFrame(dialog, "p1-file-dialog-" + code);
                    dialog.Close(null); await file;
                    var confirmation = ChoiceDialog.ShowAsync(window, L.T("jpeg.title"), L.F("jpeg.confirm", "photo.jpg"),
                        [L.T("jpeg.apply"), L.T("common.cancel")], 1, 1);
                    await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                    dialog = window.OwnedWindows[0]; await ViewerUi.Settle(); CheckDialog(dialog);
                    ViewerUi.SaveFrame(dialog, "p1-jpeg-dialog-" + code); dialog.Close(1); await confirmation;
                }
            }
            finally { foreach (var owned in window.OwnedWindows.ToArray()) owned.Close(); window.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });

    private static void CheckDialog(Window window)
    {
        foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0
            && t.FindAncestorOfType<TextBox>() is null && t.FindAncestorOfType<ComboBox>() is null))
        {
            if (text.TextWrapping == TextWrapping.NoWrap && text.TextTrimming == TextTrimming.None)
                Assert.True(text.DesiredSize.Width <= text.Bounds.Width + text.Margin.Left + text.Margin.Right + 1, text.Text);
            var end = text.TranslatePoint(new Point(text.Bounds.Width, text.Bounds.Height), window);
            Assert.True(end is null || (end.Value.X <= window.ClientSize.Width + 1 && end.Value.Y <= window.ClientSize.Height + 1), text.Text);
        }
    }
    [Fact]
    public Task RawPreviewIsReplacedByFullPixelsWithoutChangingItsDisplayedFraming()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show();
            var gate = (SemaphoreSlim)typeof(MainWindow).GetField("ViewerDecodeSlot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var held = false;
            var viewer = ViewerUi.Control<Image>(window, "Viewer");
            viewer.PropertyChanged += (_, e) =>
            {
                if (!held && e.Property == Image.SourceProperty && viewer.Source is Bitmap bitmap && bitmap.PixelSize.Width == 12)
                    held = gate.Wait(0);
            };
            try
            {
                Apply(window, new ViewerSettings { RawMode = 1, OpeningZoom = 3 });
                var opening = ViewerUi.Open(window, ViewerUi.Fixture("raw-cfa12-preview.dng"));
                await ViewerUi.Until(() => held && ViewerUi.Control<Border>(window, "PreviewBanner").IsVisible);
                await window.Actions.ExecuteAsync("view.zoomIn");
                var width = viewer.Width;
                ViewerUi.SaveFrame(window, "p1-raw-preview");
                held = false; gate.Release();
                await opening;
                Assert.Equal(new PixelSize(48, 64), ((Bitmap)viewer.Source!).PixelSize);
                Assert.False(ViewerUi.Control<Border>(window, "PreviewBanner").IsVisible);
                Assert.Equal(width, viewer.Width, 5);
                ViewerUi.SaveFrame(window, "p1-raw-full");
            }
            finally { if (held) gate.Release(); window.Close(); }
            return 0;
        });
    [Fact]
    public Task ClipboardImageHasOwnedStorageAndIsExcludedFromFileManagementAndHistory()
        => ViewerUi.Run(async () =>
        {
            if (ViewerUi.NativeDesktop) return 0; // Real clipboard belongs to the user; exercise headless only.
            var window = ViewerUi.Show();
            string? temporary = null;
            try
            {
                var original = ViewerUi.Fixture("pillow.bmp");
                await ViewerUi.Open(window, original);
                await window.Actions.ExecuteAsync("edit.copyImage");
                await window.Actions.ExecuteAsync("file.pasteImage");
                temporary = ViewerUi.Field<string>(window, "_shownPath");
                Assert.NotEqual(original, temporary); Assert.True(File.Exists(temporary));
                Assert.False(window.Actions.CanExecute("file.rename")); Assert.False(window.Actions.CanExecute("file.delete"));
                Assert.DoesNotContain(temporary, ViewerUi.Field<PicviumSettings>(window, "_preferences").History.Files);
                Assert.True(window.Actions.CanExecute("file.saveAs"));
                await ViewerUi.Open(window, original);
                await ViewerUi.Until(() => !File.Exists(temporary));
            }
            finally { window.Close(); }
            return 0;
        });
    private static void Apply(MainWindow window, ViewerSettings settings)
    {
        var current = ViewerUi.Field<PicviumSettings>(window, "_preferences");
        typeof(MainWindow).GetMethod("ApplyPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [current with { Viewer = settings }]);
    }

    [Fact]
    public Task SortWrapSettingsAndGestureZoomKeepThePointerAnchor()
        => ViewerUi.Run(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("picvium-p1-order-").FullName;
            var first = Path.Combine(directory, "a.bmp"); var second = Path.Combine(directory, "b.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), first); File.Copy(first, second);
            File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddHours(-2)); File.SetLastWriteTimeUtc(second, DateTime.UtcNow.AddHours(-1));
            var window = ViewerUi.Show();
            try
            {
                Apply(window, new ViewerSettings { Sort = 2, Descending = true, Wrap = true, OpeningZoom = 3, Background = 1, Dark = true, EnlargeSmall = true });
                await ViewerUi.Open(window, second);
                await ViewerUi.Until(() => ViewerUi.Field<ImageFolder?>(window, "_folder")?.Count == 2);
                var folder = ViewerUi.Field<ImageFolder>(window, "_folder"); Assert.Equal(second, folder.Paths[0]); Assert.Equal(first, folder.Target(NavigationStep.Previous));
                Assert.Equal(1, ViewerUi.Field<double>(window, "_zoom")); Assert.IsType<DrawingBrush>(ViewerUi.Control<Border>(window, "ViewerHost").Background);
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                host.RaiseEvent(new PinchEventArgs(1.5, new Point(host.Bounds.Width / 2, host.Bounds.Height / 2)));
                Assert.Equal(1.5, ViewerUi.Field<double>(window, "_zoom"), 5);
                host.RaiseEvent(new PinchEndedEventArgs());
                ViewerUi.Key(window, Key.Left);
                await ViewerUi.Until(() => ViewerUi.Field<string?>(window, "_shownPath") == first && ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null);
                Assert.Equal(1, ViewerUi.Field<double>(window, "_zoom"));
                ViewerUi.SaveFrame(window, "p1-dark-checker");
            }
            finally { window.Close(); Directory.Delete(directory, true); }
            return 0;
        });

    [Fact]
    public Task FolderWatcherReflectsAddRenameDeleteAndRecoversFromAnEmptyFolder()
        => ViewerUi.Run(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("picvium-p1-watch-").FullName;
            var first = Path.Combine(directory, "a.bmp"); var second = Path.Combine(directory, "b.bmp"); var renamed = Path.Combine(directory, "c.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), first);
            var window = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(window, first); await ViewerUi.Until(() => ViewerUi.Field<FileSystemWatcher?>(window, "_watcher") is not null);
                File.Copy(first, second);
                await ViewerUi.Until(() => ViewerUi.Field<ImageFolder?>(window, "_folder")?.Count == 2);
                Assert.Equal(first, ViewerUi.Field<string?>(window, "_shownPath"));
                await ViewerUi.Until(() => ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null);
                var timestamp = File.GetLastWriteTimeUtc(first); var bytes = File.ReadAllBytes(first);
                var offset = BitConverter.ToInt32(bytes, 10); bytes[offset] = 0; bytes[offset + 1] = 255; bytes[offset + 2] = 255;
                var decodes = MainWindow.ViewerNativeDecodes;
                File.WriteAllBytes(first, bytes); File.SetLastWriteTimeUtc(first, timestamp);
                await ViewerUi.Until(() => MainWindow.ViewerNativeDecodes > decodes && ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null);
                Assert.Equal(new byte[] {255,255,0,255}, ViewerUi.Pixel((Bitmap)ViewerUi.Control<Image>(window, "Viewer").Source!, 0, 47));
                File.Move(first, renamed);
                await ViewerUi.Until(() => ViewerUi.Field<string?>(window, "_shownPath") == second);
                await ViewerUi.Until(() => ViewerUi.Field<CancellationTokenSource?>(window, "_openRequest") is null);
                File.Delete(second); File.Delete(renamed);
                await ViewerUi.Until(() => ViewerUi.Field<string?>(window, "_shownPath") is null);
                File.Copy(ViewerUi.Fixture("pillow.bmp"), renamed);
                await ViewerUi.Until(() => ViewerUi.Field<string?>(window, "_shownPath") == renamed);
                Assert.Equal(1, ViewerUi.Field<ImageFolder>(window, "_folder").Count);
            }
            finally { window.Close(); Directory.Delete(directory, true); }
            return 0;
        });

    [Fact]
    public Task MultipleFilesAreAnIsolatedListAndFileCopyNeverOverwrites()
        => ViewerUi.Run(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("picvium-p1-files-").FullName;
            var first = Path.Combine(directory, "a.bmp"); var second = Path.Combine(directory, "b.bmp"); var other = Path.Combine(directory, "extra.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), first); File.Copy(first, second); File.Copy(first, other);
            var destination = Directory.CreateDirectory(Path.Combine(directory, "target")).FullName;
            var window = ViewerUi.Show();
            try
            {
                await window.OpenSelectionAsync([first, second]);
                Assert.Equal(2, ViewerUi.Field<ImageFolder>(window, "_folder").Count);
                var copy = Path.Combine(destination, "copy.bmp"); await window.TransferFileAsync(first, copy, false);
                Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(copy));
                await Assert.ThrowsAsync<IOException>(() => window.TransferFileAsync(second, copy, false));
                var moved = Path.Combine(destination, "renamed.bmp"); await window.TransferFileAsync(first, moved, true);
                Assert.False(File.Exists(first)); Assert.True(File.Exists(moved));
                Assert.Equal(2, ViewerUi.Field<ImageFolder>(window, "_folder").Count); Assert.Equal(moved, ViewerUi.Field<string>(window, "_shownPath"));
                Assert.Contains(moved, ViewerUi.Field<PicviumSettings>(window, "_preferences").History.Files);
            }
            finally { window.Close(); Directory.Delete(directory, true); }
            return 0;
        });

    [Fact]
    public Task SlideshowSpacePausesAndEscapeStopsWithoutClosingTheWindow()
        => ViewerUi.Run(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("picvium-p1-slide-").FullName;
            var first = Path.Combine(directory, "a.bmp"); var second = Path.Combine(directory, "b.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), first); File.Copy(first, second);
            var window = ViewerUi.Show();
            try
            {
                Apply(window, new ViewerSettings { SlideSeconds = 1, SlideRepeat = true, SlideFullScreen = false });
                await ViewerUi.Open(window, first); await ViewerUi.Until(() => window.Actions.CanExecute("view.slideshow"));
                await window.Actions.ExecuteAsync("view.slideshow");
                ViewerUi.Key(window, Key.Space); Assert.True(ViewerUi.Field<bool>(window, "_slidePaused"));
                await Task.Delay(1200, TestContext.Current.CancellationToken); Assert.Equal(first, ViewerUi.Field<string>(window, "_shownPath"));
                ViewerUi.Key(window, Key.Space);
                await ViewerUi.Until(() => ViewerUi.Field<string>(window, "_shownPath") == second);
                ViewerUi.Key(window, Key.Escape); Assert.True(window.IsVisible); Assert.Null(ViewerUi.Field<SlideshowSequence?>(window, "_slideshow"));
            }
            finally { window.Close(); Directory.Delete(directory, true); }
            return 0;
        });
}
