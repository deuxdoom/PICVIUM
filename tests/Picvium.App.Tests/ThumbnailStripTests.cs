using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Picvium.App.Platform;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

// T2-02 / MASTER_SPEC [3.8]: a 10,000-image folder builds and decodes only what the filmstrip shows.
public sealed class ThumbnailStripTests : IDisposable
{
    [Fact]
    public void LargeFilmstripCreatesOnlyAccessedItemsAndKeepsStableIdentity()
    {
        var files = Enumerable.Range(0, 10_000).Select(i => System.IO.Path.Combine(_folder, $"img{i:D5}.bmp")).ToArray();
        var folder = new Picvium.Core.Viewing.ImageFolder(_folder, files, files[0], StringComparer.OrdinalIgnoreCase);
        var items = new ThumbnailItems(folder);
        Assert.Equal(10_000, items.Count);
        Assert.Equal(0, items.CreatedCount);
        var last = (ThumbnailItem)items[9999];
        Assert.Same(last, items[9999]);
        Assert.Equal(9999, items.IndexOf(last));
        Assert.Same(last, items.FindCreated(files[9999].ToUpperInvariant()));
        Assert.Equal(1, items.CreatedCount);
        Assert.Null(items.FindCreated(files[0]));
    }
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-strip-").FullName;

    public ThumbnailStripTests()
    {
        var bmp = File.ReadAllBytes(ViewerUi.Fixture("pillow.bmp"));
        for (var i = 0; i < 10_000; i++) File.WriteAllBytes(Path.Combine(_folder, $"img{i:D5}.bmp"), bmp);
        File.Copy(ViewerUi.Fixture("orient-6.jpg"), Path.Combine(_folder, "img00000a.jpg"));
        File.WriteAllBytes(Path.Combine(_folder, "img00000b.png"), [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]); // truncated PNG
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    [Fact]
    public Task FilmstripVirtualizesDecodesOnlyVisibleFilesFollowsNavigationAndPersists()
        => ViewerUi.Run(async () =>
        {
            var paths = ViewerUi.UserPaths(Directory.CreateTempSubdirectory("picvium-strip-settings-").FullName);
            var window = ViewerUi.Show(1200, 800);
            try
            {
                await window.InitializePreferencesAsync(paths);
                await ViewerUi.Open(window, Path.Combine(_folder, "img00000.bmp"));
                var position = ViewerUi.Control<TextBlock>(window, "PositionInfo");
                await ViewerUi.Until(() => position.Text == "[1/10002]");
                var strip = ViewerUi.Control<Border>(window, "ThumbnailStrip");
                var list = ViewerUi.Control<ListBox>(window, "ThumbnailList");
                Assert.False(strip.IsVisible);
                var decodesBefore = MainWindow.ThumbnailDecodes;
                ViewerUi.Key(window, Key.F, KeyModifiers.Control | KeyModifiers.Shift);
                await ViewerUi.Settle();
                Assert.True(strip.IsVisible);
                Assert.True(ViewerUi.Control<MenuItem>(window, "ThumbnailsMenu").IsChecked);
                Assert.InRange(((ThumbnailItems)list.ItemsSource!).CreatedCount, 5, 60);
                var items = list.ItemsSource!.Cast<ThumbnailItem>().ToArray();
                Assert.Equal(10_002, items.Length);
                Assert.Equal(0, list.SelectedIndex);
                var realized = list.GetRealizedContainers().Select(c => (ThumbnailItem)c.DataContext!).ToArray();
                Assert.InRange(realized.Length, 5, 60);
                await ViewerUi.Until(() => realized.All(i => i.Thumbnail is not null || i.Failed));
                await ViewerUi.Settle();
                var decodes = MainWindow.ThumbnailDecodes - decodesBefore;
                Assert.InRange(decodes, realized.Length, realized.Length + 8); // nothing beyond what is on screen

                // EXIF orientation as in the viewer; an unreadable file shows its extension instead of a picture.
                var oriented = items.Single(i => i.Name == "img00000a.jpg");
                Assert.Equal((48, 64), (oriented.Thumbnail!.PixelSize.Width, oriented.Thumbnail.PixelSize.Height));
                var broken = items.Single(i => i.Name == "img00000b.png");
                Assert.True(broken.Failed);
                Assert.Equal("PNG", broken.Extension);
                ViewerUi.SaveFrame(window, "thumbnail-strip");

                // Clicking a thumbnail opens it; the arrow keys move the strip's selection with the shown image.
                var target = list.GetRealizedContainers().Single(c => ((ThumbnailItem)c.DataContext!).Name == "img00002.bmp");
                ViewerUi.Click(target);
                await ViewerUi.Until(() => position.Text == "[5/10002]");
                Assert.Equal(4, list.SelectedIndex);
                ViewerUi.Key(window, Key.Right);
                await ViewerUi.Until(() => position.Text == "[6/10002]");
                Assert.Equal(5, list.SelectedIndex);
                ViewerUi.Key(window, Key.End);
                await ViewerUi.Until(() => position.Text == "[10002/10002]");
                await ViewerUi.Settle();
                Assert.Equal(10_001, list.SelectedIndex);
                Assert.Contains(list.GetRealizedContainers(), c => ((ThumbnailItem)c.DataContext!).Index == 10_001);
                Assert.InRange(MainWindow.ThumbnailDecodes - decodesBefore, decodes, decodes + 80);

                // Recycle containers while requests are pending, then return to the same viewport. Cancellation
                // must not leave re-realized items blank or start a decode for every intermediate position.
                var beforeScroll = MainWindow.ThumbnailDecodes;
                foreach (var index in new[] { 100, 8000, 200, 5000, 10_001 }) list.ScrollIntoView(index);
                await ViewerUi.Settle();
                var finalViewport = list.GetRealizedContainers().Select(c => (ThumbnailItem)c.DataContext!).ToArray();
                await ViewerUi.Until(() => finalViewport.All(i => i.Thumbnail is not null || i.Failed));
                Assert.InRange(MainWindow.ThumbnailDecodes - beforeScroll, 0, 60);

                // Full screen shows the image only; the strip comes back after.
                ViewerUi.Key(window, Key.F);
                await ViewerUi.Settle();
                Assert.False(strip.IsVisible);
                ViewerUi.Key(window, Key.F);
                await ViewerUi.Settle();
                Assert.True(strip.IsVisible);
                window.Close();
                await ViewerUi.Until(() => !window.IsVisible);
                using var store = new SettingsStore(paths);
                Assert.True((await store.LoadAsync(TestContext.Current.CancellationToken)).Settings.Appearance.ShowThumbnails);
            }
            finally { window.Close(); }
            return 0;
        });
}
