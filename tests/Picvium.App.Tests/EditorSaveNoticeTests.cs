using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Controls;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorSaveNoticeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-save-notice-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Source()
    {
        var source = Path.Combine(_root, "source.bmp");
        File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
        return source;
    }

    private string Output(string name)
    {
        // A save in the currently watched folder can legitimately reload the image and clear its notice.
        // Use a different folder to verify the dismissal timer independently of file watcher events.
        var folder = Directory.CreateDirectory(Path.Combine(_root, Path.GetFileNameWithoutExtension(name))).FullName;
        return Path.Combine(folder, name);
    }

    private static async Task Finished(MainWindow owner)
        => await ViewerUi.Until(() => !ViewerUi.Field<bool>(owner, "_editorOpening"));

    private static async Task Rotate(EditorWindow editor, string dimensions)
    {
        await Select(editor, "Rotate");
        await Click(Find<Button>(editor, "EditorRotateRight"));
        await ViewerUi.Until(() => Find<TextBlock>(editor, "EditorDimensions").Text!.StartsWith(dimensions, StringComparison.Ordinal)
            && Find<Button>(editor, "EditorSaveButton").IsEnabled);
    }

    private static async Task NoticeDisappears(MainWindow owner, string? capture = null)
    {
        var banner = ViewerUi.Control<Border>(owner, "StatusBanner");
        var elapsed = Stopwatch.StartNew();
        Assert.True(banner.IsVisible);
        Assert.Contains("저장했습니다", ViewerUi.Control<TextBlock>(owner, "StatusText").Text);
        if (capture is not null) ViewerUi.SaveFrame(owner, capture);
        var remaining = TimeSpan.FromSeconds(2) - elapsed.Elapsed;
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, TestContext.Current.CancellationToken);
        Assert.True(banner.IsVisible);
        await ViewerUi.Until(() => !banner.IsVisible);
        Assert.InRange(elapsed.Elapsed.TotalSeconds, 2.7, 5);
    }

    [Fact]
    public Task LeavingAnUnchangedEditorDoesNotSaveOrShowASaveNotice()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner);
                await Click(Find<Button>(editor, "EditorDoneButton")); await Finished(owner);
                Assert.Null(editor.SavedPath);
                Assert.False(ViewerUi.Control<Border>(owner, "StatusBanner").IsVisible);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DiscardingChangesDoesNotAnnounceASaveAndKeepsAnyPreviouslySavedFile(bool savedEarlier)
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var sourceHash = SHA256.HashData(File.ReadAllBytes(source));
            var target = Output("saved.png"); byte[]? savedHash = null;
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner);
                await Rotate(editor, "48 × 64");
                if (savedEarlier)
                {
                    Assert.True(await editor.SaveEditorToAsync(target));
                    savedHash = SHA256.HashData(File.ReadAllBytes(target));
                    await Rotate(editor, "64 × 48");
                }
                editor.Close();
                await ViewerUi.Until(() => editor.OwnedWindows.Count == 1);
                await Click(Find<Button>(editor.OwnedWindows.Single(), "ChoiceButton2"));
                Assert.True(editor.IsVisible); // Cancel keeps the pending changes and the editor open.
                await CloseDiscard(editor); await Finished(owner);
                Assert.False(ViewerUi.Control<Border>(owner, "StatusBanner").IsVisible);
                Assert.Equal(sourceHash, SHA256.HashData(File.ReadAllBytes(source)));
                Assert.Equal(savedEarlier ? target : null, editor.SavedPath);
                Assert.Equal(savedEarlier ? target : source, ViewerUi.Field<string>(owner, "_shownPath"));
                if (savedEarlier)
                {
                    Assert.Equal(savedHash, SHA256.HashData(File.ReadAllBytes(target)));
                    Assert.StartsWith("48 × 64", ViewerUi.Control<TextBlock>(owner, "DimensionsInfo").Text);
                }
                else Assert.False(File.Exists(target));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task OpeningTheEditorClearsAnEarlierViewerSaveNotice()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var target = Output("viewer.png");
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); Assert.True(await owner.SaveToAsync(target));
                Assert.True(ViewerUi.Control<Border>(owner, "StatusBanner").IsVisible);
                editor = await Open(owner);
                Assert.False(ViewerUi.Control<Border>(owner, "StatusBanner").IsVisible);
                await CloseDiscard(editor); await Finished(owner);
                Assert.Null(editor.SavedPath);
                Assert.False(ViewerUi.Control<Border>(owner, "StatusBanner").IsVisible);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task AnActualEditorSaveShowsTheOutputAndDismissesTheNoticeAfterThreeSeconds()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source));
            var target = Output("edited.png");
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner);
                await Rotate(editor, "48 × 64"); Assert.True(await editor.SaveEditorToAsync(target));
                editor.Close(); await Finished(owner);
                Assert.Equal(target, ViewerUi.Field<string>(owner, "_shownPath"));
                Assert.Contains("edited.png", ViewerUi.Control<TextBlock>(owner, "StatusText").Text);
                await NoticeDisappears(owner, "editor-save-notice-visible");
                ViewerUi.SaveFrame(owner, "editor-save-notice-dismissed");
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task ViewerSaveNoticesExpireAndDoNotDismissALaterError()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show();
            try
            {
                await ViewerUi.Open(owner, Source());
                Assert.True(await owner.SaveToAsync(Output("saved.png")));
                await NoticeDisappears(owner);
                Assert.True(await owner.SaveToAsync(Output("again.png")));
                Assert.False(await owner.SaveToAsync(Output("unsupported.xyz")));
                var error = ViewerUi.Control<TextBlock>(owner, "StatusText").Text;
                await Task.Delay(3300, TestContext.Current.CancellationToken);
                Assert.True(ViewerUi.Control<Border>(owner, "StatusBanner").IsVisible);
                Assert.Equal(error, ViewerUi.Control<TextBlock>(owner, "StatusText").Text);
            }
            finally { owner.Close(); }
            return 0;
        });
}
