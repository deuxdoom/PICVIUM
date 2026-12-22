using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.App.Platform;
using Picvium.Core.Settings;

namespace Picvium.App.Tests;

// B-65: secondary windows, batch input and output, and settings changed while a save is running.
public sealed class WindowConvenienceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-windows-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);
    private string At(string name) => Path.Combine(_folder, name);
    private static T Find<T>(Window window, string name) where T : Control
        => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public Task HistogramClosesWithEscapeAndCompareButtonsHaveNoMenuMarks()
        => ViewerUi.Run(async () =>
        {
            var histogram = new HistogramWindow(ViewerUi.Fixture("pillow.bmp"), 0);
            histogram.Show(); await ViewerUi.Settle();
            ViewerUi.Key(histogram, Key.Escape);
            Assert.False(histogram.IsVisible);
            var compare = new CompareWindow([ViewerUi.Fixture("pillow.bmp"), ViewerUi.Fixture("orient-6.jpg")]);
            compare.Show(); await ViewerUi.Settle();
            try
            {
                var labels = compare.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).OfType<string>().ToArray();
                Assert.Equal(3, labels.Length);
                Assert.All(labels, label => Assert.DoesNotContain("_", label));
            }
            finally { compare.Close(); }
            return 0;
        });

    [Fact]
    public Task DestinationDialogOffersTheFolderPickerButRenameDoesNot()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show();
            try
            {
                foreach (var folder in new[] { true, false })
                {
                    var result = FileTextDialog.ShowAsync(owner, "title", "label", _folder, folder ? [_folder] : null, folder);
                    await ViewerUi.Until(() => owner.OwnedWindows.OfType<FileTextDialog>().Any()); await ViewerUi.Settle();
                    var dialog = owner.OwnedWindows.OfType<FileTextDialog>().Single();
                    Assert.Equal(folder, dialog.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "FileTextBrowse"));
                    Assert.True(Find<TextBox>(dialog, "FileTextInput").Bounds.Width > 200);
                    ViewerUi.SaveFrame(dialog, "b65-destination-" + folder);
                    ViewerUi.Click(Find<Button>(dialog, "FileTextApply"));
                    Assert.Equal(_folder, await result);
                }
            }
            finally { owner.Close(); }
            return 0;
        });

    [Fact]
    public Task BatchTakesDroppedItemsRemovesWithDeleteAndOpensTheResultFolder()
        => ViewerUi.Run(async () =>
        {
            Directory.CreateDirectory(At("album")); Directory.CreateDirectory(At("empty"));
            File.Copy(ViewerUi.Fixture("pillow.bmp"), At("album/a.bmp"));
            File.Copy(ViewerUi.Fixture("pillow.bmp"), At("album/b.bmp"));
            File.Copy(ViewerUi.Fixture("pillow.bmp"), At("loose.bmp"));
            File.WriteAllText(At("notes.txt"), "not an image");
            var openFolder = DesktopShell.OpenFolder;
            var opened = new List<string>();
            DesktopShell.OpenFolder = (_, folder) => { opened.Add(folder); return Task.FromResult(true); };
            var dialog = new BatchConvertWindow([], _ => 90);
            dialog.Show(); await ViewerUi.Settle();
            try
            {
                var files = Find<ListBox>(dialog, "BatchFiles"); var start = Find<Button>(dialog, "BatchStart");
                var open = dialog.GetLogicalButton("BatchOpenOutput");
                await dialog.AddPathsAsync(() => Task.FromResult(new[] { At("empty"), At("notes.txt") }));
                Assert.Equal(0, files.ItemCount);
                Assert.Equal(L.T("batch.noneFound"), Find<TextBlock>(dialog, "BatchStatus").Text);
                await dialog.AddPathsAsync(() => Task.FromResult(new[] { At("album"), At("notes.txt"), At("loose.bmp") }));
                await ViewerUi.Until(() => start.IsEnabled && files.ItemCount == 3);
                Assert.False(open.IsVisible);

                files.SelectedIndex = 0; await ViewerUi.Settle();
                files.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete, Source = files });
                await ViewerUi.Until(() => start.IsEnabled && files.ItemCount == 2);

                var output = Find<TextBox>(dialog, "BatchOutput"); output.Text = At("result");
                await ViewerUi.Settle(); await ViewerUi.Until(() => start.IsEnabled);
                ViewerUi.Click(start);
                await ViewerUi.Until(() => dialog.Result is { Succeeded: 2 } && open.IsVisible);
                await ViewerUi.Settle();
                ViewerUi.SaveFrame(dialog, "b65-batch-finished");
                ViewerUi.Click(open);
                await ViewerUi.Until(() => opened.Count == 1);
                Assert.Equal(At("result"), opened[0]);
                output.Text = At("another");
                await ViewerUi.Until(() => !open.IsVisible);
            }
            finally { DesktopShell.OpenFolder = openFolder; dialog.Close(); }
            return 0;
        });

    [Fact]
    public Task SettingsChangedDuringASaveAreWrittenByTheSameSave()
        => ViewerUi.Run(async () =>
        {
            var paths = ViewerUi.UserPaths(At("profile"));
            var window = ViewerUi.Show();
            try
            {
                await window.InitializePreferencesAsync(paths);
                Task<bool> Persist() => (Task<bool>)typeof(MainWindow).GetMethod("PersistPreferencesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;
                void Change(int quality)
                {
                    var current = ViewerUi.Field<PicviumSettings>(window, "_preferences");
                    typeof(MainWindow).GetField("_preferences", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(window, current with { Export = current.Export with { JpegQuality = quality } });
                    typeof(MainWindow).GetField("_preferencesDirty", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
                }
                Change(41); var first = Persist();
                Change(42); var second = Persist();
                Assert.Same(first, second); // the running save covers both
                Assert.True(await second);
                Assert.False(ViewerUi.Field<bool>(window, "_preferencesDirty"));
                using var store = new SettingsStore(paths);
                Assert.Equal(42, (await store.LoadAsync(TestContext.Current.CancellationToken)).Settings.Export.JpegQuality);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task OneDisplayUpdateRecalculatesTheCommandsOnceAtTheEnd()
        => ViewerUi.Run(() =>
        {
            var window = ViewerUi.Show();
            try
            {
                const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
                var refresh = typeof(MainWindow).GetMethod("RefreshActionControls", Private, [])!.CreateDelegate<Action>(window);
                var once = typeof(MainWindow).GetMethod("RefreshActionsOnce", Private)!.CreateDelegate<Action<Action>>(window);
                var menu = window.FindControl<MenuItem>("RotateMenu")!;
                Assert.False(menu.IsEnabled); // nothing is open
                once(() =>
                {
                    menu.IsEnabled = true; refresh(); Assert.True(menu.IsEnabled);
                    once(refresh); Assert.True(menu.IsEnabled); // the outermost update decides
                });
                Assert.False(menu.IsEnabled);
                // A failing update still leaves the commands correct and later refreshes working.
                Assert.Throws<InvalidOperationException>(() => once(() => { menu.IsEnabled = true; refresh(); throw new InvalidOperationException(); }));
                Assert.False(menu.IsEnabled);
                menu.IsEnabled = true; refresh();
                Assert.False(menu.IsEnabled);
            }
            finally { window.Close(); }
            return Task.FromResult(0);
        });
}

file static class HiddenControls
{
    // An invisible button has no visual parent chain guarantee before its first layout; the logical tree always has it.
    internal static Button GetLogicalButton(this Window window, string name)
        => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<Button>().Single(b => b.Name == name);
}
