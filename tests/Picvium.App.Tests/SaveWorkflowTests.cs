using Avalonia.Controls;
using Picvium.App.Localization;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class SaveWorkflowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-save-workflow-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData("pillow-3page.tif", "document.tif", 1)]
    [InlineData("pillow-anim.gif", "movie.gif", null)]
    [InlineData("pillow.bmp", "misnamed.jpg", null)]
    public Task ConfirmedPickerResultCannotFlattenOrReformatTheOriginal(string fixture, string name, int? page)
        => ViewerUi.Run(async () =>
        {
            var source = Path.Combine(_folder, name);
            File.Copy(ViewerUi.Fixture(fixture), source);
            var before = File.ReadAllBytes(source);
            var owner = ViewerUi.Show();
            EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source, page);
                Assert.True(owner.Actions.CanExecute("file.saveAs"));
                Assert.False(await owner.SaveToAsync(source, sourceOverwriteConfirmed: true));
                Assert.Equal(before, File.ReadAllBytes(source));
                editor = await Open(owner);
                Assert.False(await editor.SaveEditorToAsync(source, sourceOverwriteConfirmed: true));
                Assert.Equal(L.T("save.keepSource"), Find<TextBlock>(editor, "EditorStatus").Text);
                Assert.Null(editor.SavedPath);
                var copy = Path.Combine(_folder, "export.png");
                Assert.True(await editor.SaveEditorToAsync(copy));
                Assert.False(Find<Button>(editor, "EditorSaveOriginalButton").IsEnabled);
                editor.Close();
                await ViewerUi.Until(() => ViewerUi.Field<string>(owner, "_shownPath") == copy);
                using var output = ImageDecoder.Decode(copy, TestContext.Current.CancellationToken);
                Assert.Equal(ImageFileFormat.Png, output.Format);
                Assert.Equal(before, File.ReadAllBytes(source));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task LockedOriginalDoesNotEscapeTheSaveHandlerAndSnapshotAllowsRetryElsewhere()
        => ViewerUi.Run(async () =>
        {
            var source = Path.Combine(_folder, "locked.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
            var before = File.ReadAllBytes(source);
            var owner = ViewerUi.Show();
            EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source);
                editor = await Open(owner);
                using (var held = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.False(await editor.SaveEditorToAsync(source, sourceOverwriteConfirmed: true));
                    Assert.Contains("locked.bmp", Find<TextBlock>(editor, "EditorStatus").Text);
                    Assert.True(Find<Button>(editor, "EditorSaveButton").IsEnabled);
                    Assert.Null(editor.SavedPath);
                }
                var copy = Path.Combine(_folder, "copy.png");
                Assert.True(await editor.SaveEditorToAsync(copy));
                editor.Close();
                await ViewerUi.Until(() => ViewerUi.Field<string>(owner, "_shownPath") == copy);
                Assert.Equal(before, File.ReadAllBytes(source));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task BatchPolicyTracksMetadataAndFolderOptionsAndShowsInputErrors()
        => ViewerUi.Run(async () =>
        {
            var subfolder = Directory.CreateDirectory(Path.Combine(_folder, "nested")).FullName;
            var source = Path.Combine(subfolder, "photo.bmp");
            File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
            var owner = ViewerUi.Show();
            var window = new BatchConvertWindow([], _ => 90);
            var shown = window.ShowDialog(owner);
            try
            {
                await ViewerUi.Settle();
                var policy = Find<TextBlock>(window, "BatchPolicy");
                Assert.Equal(L.T("batch.warning"), policy.Text);
                window.AddSources(["invalid\0file"]);
                var error = Find<TextBlock>(window, "BatchStatus");
                Assert.True(error.IsVisible);
                Assert.Equal(L.T("batch.invalid"), error.Text);
                window.AddSources([source], _folder);
                var output = Path.Combine(_folder, "out");
                Find<TextBox>(window, "BatchOutput").Text = output;
                await Click(Find<Button>(window, "BatchAdvanced"));
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                var options = Assert.IsType<BatchOptionsWindow>(window.OwnedWindows.Single());
                Find<CheckBox>(options, "BatchKeepFolders").IsChecked = true;
                Find<CheckBox>(options, "BatchKeepMetadata").IsChecked = true;
                await Click(Find<Button>(options, "BatchOptionsApply"));
                var start = Find<Button>(window, "BatchStart");
                await ViewerUi.Until(() => start.IsEnabled && policy.Text == L.T("batch.warningKeep"));
                await Click(start);
                await ViewerUi.Until(() => window.Result is not null);
                Assert.Equal(1, window.Result!.Succeeded);
                Assert.True(File.Exists(Path.Combine(output, "nested", "photo.png")));
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.Close(); owner.Close();
            }
            await shown;
            return 0;
        });
}
