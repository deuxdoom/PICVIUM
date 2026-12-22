using System.Reflection;
using Avalonia.Controls;
using Picvium.Imaging;

namespace Picvium.App.Tests;

public sealed class ViewerCloseWorkTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-close-work-").FullName;
    private string Copy(string name)
    {
        var path = Path.Combine(_folder, name);
        File.Copy(ViewerUi.Fixture("pillow.bmp"), path);
        return path;
    }
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void FolderCandidatesStillMatchEveryAvailableFormatAndExcludeMissingBackends()
    {
        var formats = Enum.GetValues<ImageFileFormat>().Select(ImageFormats.Get).ToArray();
        foreach (var extension in formats.SelectMany(format => format.Extensions))
            File.WriteAllBytes(Path.Combine(_folder, "item." + extension), []);
        var listing = MainWindow.ListFolder(Path.Combine(_folder, "item.bmp"), TestContext.Current.CancellationToken);
        var expected = ImageFormats.All.SelectMany(format => format.Extensions).Order(StringComparer.Ordinal);
        var actual = listing.Paths.Select(path => Path.GetExtension(path).TrimStart('.')).Order(StringComparer.Ordinal);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public Task ImmediateCloseBeforeFirstPaintDoesNotStartTheCommandLineDecode()
        => ViewerUi.Run(async () =>
        {
            var window = new MainWindow();
            var count = MainWindow.ViewerNativeDecodes;
            var pending = window.OpenExternalAsync(Copy("startup.bmp"));
            window.Show();
            window.Close();
            await pending.WaitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(count, MainWindow.ViewerNativeDecodes);
            Assert.Null(ViewerUi.Control<Image>(window, "Viewer").Source);
            return 0;
        });

    [Fact]
    public Task ClosingImmediatelyDoesNotDecodeAdjacentImages()
        => ViewerUi.Run(async () =>
        {
            var first = Copy("first.bmp"); Copy("second.bmp");
            var window = ViewerUi.Show();
            try
            {
                var count = MainWindow.ViewerPrefetchDecodes;
                await ViewerUi.Open(window, first);
                await ViewerUi.Until(() => window.PrefetchCompletion is not null);
                var prefetch = window.PrefetchCompletion!;
                window.Close();
                await prefetch.WaitAsync(TestContext.Current.CancellationToken);
                Assert.Equal(count, MainWindow.ViewerPrefetchDecodes);
                Assert.Equal(0, MainWindow.ViewerCachedBytes);
                Assert.Null(ViewerUi.Field<CancellationTokenSource?>(window, "_prefetchRequest"));
                Assert.Null(ViewerUi.Control<Image>(window, "Viewer").Source);
            }
            finally { window.Close(); }
            return 0;
        });

    [Fact]
    public Task CancelledCloseRestartsThePendingOpenAndKeepsTheViewerUsable()
        => ViewerUi.Run(async () =>
        {
            var first = Copy("first.bmp"); var second = Copy("second.bmp");
            var window = ViewerUi.Show();
            var slot = (SemaphoreSlim)typeof(MainWindow).GetField("ViewerDecodeSlot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            await slot.WaitAsync(TestContext.Current.CancellationToken);
            var held = true;
            try
            {
                var opening = ViewerUi.Open(window, first);
                var token = ViewerUi.Field<CancellationTokenSource>(window, "_openRequest").Token;
                Invoke(window, "SuspendViewerWorkForClose");
                Assert.True(token.IsCancellationRequested);
                await opening;
                Assert.Null(ViewerUi.Control<Image>(window, "Viewer").Source);
                Invoke(window, "ResumeViewerWorkAfterCancelledClose");
                slot.Release(); held = false;
                await ViewerUi.Until(() => window.Actions.CanExecute("nav.next"));
                Assert.Equal(first, ViewerUi.Field<string>(window, "_shownPath"));
                await window.Actions.ExecuteAsync("nav.next");
                await ViewerUi.Until(() => ViewerUi.Field<string?>(window, "_shownPath") == second);
                Assert.NotNull(ViewerUi.Control<Image>(window, "Viewer").Source);
            }
            finally { if (held) slot.Release(); window.Close(); }
            return 0;
        });

    [Fact]
    public Task SuspendingASelectionCancelsItsListingAndResumesOnlyTheDroppedFiles()
        => ViewerUi.Run(async () =>
        {
            var first = Copy("first.bmp"); var second = Copy("second.bmp"); Copy("excluded.bmp");
            var window = ViewerUi.Show();
            using var release = new ManualResetEventSlim();
            var testToken = TestContext.Current.CancellationToken;
            IEnumerable<string> Paths()
            {
                release.Wait(testToken);
                yield return first;
                yield return second;
            }
            try
            {
                var opening = window.OpenSelectionAsync(Paths());
                var token = ViewerUi.Field<CancellationTokenSource>(window, "_folderRequest").Token;
                Invoke(window, "SuspendViewerWorkForClose");
                release.Set();
                Assert.True(token.IsCancellationRequested);
                await opening;
                Assert.Null(ViewerUi.Field<string?>(window, "_shownPath"));
                Invoke(window, "ResumeViewerWorkAfterCancelledClose");
                await ViewerUi.Until(() => ViewerUi.Field<string?>(window, "_shownPath") == first);
                Assert.Equal(new[] { first, second }, ViewerUi.Field<string[]>(window, "_selectionPaths"));
                Assert.Null(ViewerUi.Field<string?>(window, "_watchedFolder"));
            }
            finally { release.Set(); window.Close(); }
            return 0;
        });

    private static void Invoke(MainWindow window, string name)
        => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
}
