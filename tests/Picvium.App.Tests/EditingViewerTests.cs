using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

// Geometry/export regression retained after the move from viewer editing to a separate editor window.
public sealed class EditingViewerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-editing-").FullName;
    public EditingViewerTests() => File.Copy(ViewerUi.Fixture("pillow.bmp"), Path.Combine(_folder, "a.bmp"));
    public void Dispose() => Directory.Delete(_folder, true);
    private static byte[] Pixel(EditorWindow editor, int x = 5, int y = 5)
        => ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor, "EditorImage").Source), x, y);
    private static Task Size(EditorWindow editor, int width, int height)
        => ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled && Find<TextBlock>(editor, "EditorDimensions").Text!.StartsWith($"{width} × {height}"));
    private static async Task<Window> Dialog(Window owner)
    { await ViewerUi.Until(() => owner.OwnedWindows.Count == 1); await ViewerUi.Settle(); return owner.OwnedWindows.Single(); }

    [Fact]
    public Task RotateFlipUndoRedoAndConfirmBeforeLeaving()
        => ViewerUi.Run(async () =>
        {
            var source = Path.Combine(_folder, "a.bmp"); var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source);
                ViewerUi.Key(owner, Key.E, KeyModifiers.Control);
                editor = Assert.IsType<EditorWindow>(await Dialog(owner)); await Size(editor, 64, 48);
                await Select(editor, "Rotate");
                Assert.NotNull(Find<Button>(editor, "EditorRotateRight")); // The full editor retains its own tools.
                await Click(Find<Button>(editor, "EditorRotateRight")); await Size(editor, 48, 64);
                Assert.Equal([0, 0, 255, 255], Pixel(editor)); Assert.StartsWith("*", editor.Title!);
                Assert.Equal("a.bmp - Picvium", owner.Title);
                ViewerUi.Key(editor, Key.Z, KeyModifiers.Control); await Size(editor, 64, 48);
                Assert.Equal([255, 0, 0, 255], Pixel(editor));
                ViewerUi.Key(editor, Key.Y, KeyModifiers.Control); await Size(editor, 48, 64);
                await Select(editor, "Flip"); await Click(Find<Button>(editor, "EditorFlipHorizontal"));
                await ViewerUi.Until(() => Pixel(editor) is [255, 0, 0, 255]);
                ViewerUi.SaveFrame(editor, "editing-rotated-flipped");
                editor.Close(); var dialog = await Dialog(editor);
                Assert.Contains("a.bmp", Find<TextBlock>(dialog, "ChoiceMessage").Text);
                await Click(Find<Button>(dialog, "ChoiceButton2")); Assert.True(editor.IsVisible);
                await CloseDiscard(editor); Assert.True(owner.IsVisible);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task CropModeDrawsRatioSelectionAndAppliesAnUndoableCrop()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Path.Combine(_folder, "a.bmp")); editor = await Open(owner); await Select(editor, "Crop");
                var host = Find<Border>(editor, "EditorViewport"); var scale = editor.RenderScaling;
                Assert.False(Find<Button>(editor, "EditorApplyCrop").IsEnabled);
                ViewerUi.Drag(host, new(-16 / scale, -12 / scale));
                Assert.Equal(16, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
                Assert.Equal(12, Find<NumericUpDown>(editor, "EditorCropHeight").Value);
                Assert.Equal(16 / scale, Find<Avalonia.Controls.Shapes.Rectangle>(editor, "EditorCropFrame").Width, 3);
                ViewerUi.SaveFrame(editor, "crop-selection");
                ViewerUi.Key(editor, Key.Enter); await Size(editor, 16, 12);
                Assert.Equal([255, 0, 0, 255], Pixel(editor, 8, 6));
                ViewerUi.Key(editor, Key.Z, KeyModifiers.Control); await Size(editor, 64, 48);
                Find<ComboBox>(editor, "EditorCropRatio").SelectedIndex = 2; await ViewerUi.Settle();
                ViewerUi.Drag(host, new(20 / scale, 8 / scale));
                Assert.Equal(20, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
                Assert.Equal(20, Find<NumericUpDown>(editor, "EditorCropHeight").Value);
                await Click(Find<Button>(editor, "EditorResetCrop"));
                Assert.False(Find<Button>(editor, "EditorApplyCrop").IsEnabled);
                Assert.False(editor.Title!.StartsWith('*'));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task ResizeDialogKeepsTheRatioResamplesAndRejectsOversize()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Path.Combine(_folder, "a.bmp"));
                ViewerUi.Key(owner, Key.R, KeyModifiers.Control);
                editor = Assert.IsType<EditorWindow>(await Dialog(owner)); await Size(editor, 64, 48);
                var width = Find<NumericUpDown>(editor, "EditorResizeWidth");
                width.Value = 65535; Assert.Equal(49151, Find<NumericUpDown>(editor, "EditorResizeHeight").Value);
                await Click(Find<Button>(editor, "EditorApplyResize"));
                Assert.Contains("처리 한도", Find<TextBlock>(editor, "EditorStatus").Text);
                Assert.False(editor.Title!.StartsWith('*'));
                width.Value = 32; Assert.Equal(24, Find<NumericUpDown>(editor, "EditorResizeHeight").Value);
                await Click(Find<Button>(editor, "EditorApplyResize")); await Size(editor, 32, 24);
                Assert.Equal([255, 0, 0, 255], Pixel(editor, 8, 4)); Assert.Equal([255, 255, 255, 255], Pixel(editor, 24, 20));
                Find<CheckBox>(editor, "EditorResizeKeepRatio").IsChecked = false;
                Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 100;
                Assert.Equal(24, Find<NumericUpDown>(editor, "EditorResizeHeight").Value);
                await Select(editor, "Rotate"); await Size(editor, 32, 24); // un-applied dimensions have no effect
                ViewerUi.Key(editor, Key.Z, KeyModifiers.Control); await Size(editor, 64, 48);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task SaveAsEncodesTheEditsShowsTheSavedFileAndAsksBeforeOverwritingTheSource()
        => ViewerUi.Run(async () =>
        {
            var source = Path.Combine(_folder, "a.bmp"); var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner); await Select(editor, "Rotate");
                await Click(Find<Button>(editor, "EditorRotateRight")); await Size(editor, 48, 64);
                foreach (var extension in new[] { "png", "jpg" })
                {
                    var output = Path.Combine(_folder, "out." + extension); Assert.True(await editor.SaveEditorToAsync(output));
                    using var decoded = ImageDecoder.Decode(output, TestContext.Current.CancellationToken);
                    Assert.Equal(extension == "png" ? ImageFileFormat.Png : ImageFileFormat.Jpeg, decoded.Format);
                    Assert.Equal(48, decoded.Size.Width); Assert.Equal(64, decoded.Size.Height);
                }
                Assert.False(await editor.SaveEditorToAsync(Path.Combine(_folder, "out.xyz")));
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                var refused = editor.SaveEditorToAsync(source); var dialog = await Dialog(editor);
                Assert.Contains("원본 파일 a.bmp", Find<TextBlock>(dialog, "ChoiceMessage").Text);
                await Click(Find<Button>(dialog, "ChoiceButton1")); Assert.False(await refused);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                for (var repeat = 0; repeat < 2; repeat++)
                {
                    var accepted = editor.SaveEditorToAsync(source); dialog = await Dialog(editor);
                    await Click(Find<Button>(dialog, "ChoiceButton0")); Assert.True(await accepted);
                    using var decoded = ImageDecoder.Decode(source, TestContext.Current.CancellationToken);
                    Assert.Equal(48, decoded.Size.Width); Assert.Equal(64, decoded.Size.Height); // no double rotation
                }
                Assert.NotEqual(hash, SHA256.HashData(File.ReadAllBytes(source)));
                editor.Close(); await ViewerUi.Until(() => owner.Title == "a.bmp - Picvium" && ViewerUi.Control<TextBlock>(owner, "DimensionsInfo").Text!.StartsWith("48 × 64"));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task SaveOverwritesTheOriginalAfterOneConfirmationAndTheCloseQuestionSavesDirectly()
        => ViewerUi.Run(async () =>
        {
            var source = Path.Combine(_folder, "a.bmp"); var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner);
                var save = Find<Button>(editor, "EditorSaveOriginalButton"); Assert.False(save.IsEnabled); // nothing to save yet
                await Select(editor, "Rotate"); await Click(Find<Button>(editor, "EditorRotateRight")); await Size(editor, 48, 64);
                Assert.True(save.IsEnabled);
                await Click(save); var dialog = await Dialog(editor);
                Assert.Contains("원본 파일 a.bmp", Find<TextBlock>(dialog, "ChoiceMessage").Text);
                await Click(Find<Button>(dialog, "ChoiceButton0"));
                await ViewerUi.Until(() => editor.OwnedWindows.Count == 0 && !save.IsEnabled && !editor.Title!.StartsWith('*'));
                using (var saved = ImageDecoder.Decode(source, TestContext.Current.CancellationToken))
                { Assert.Equal(ImageFileFormat.Bmp, saved.Format); Assert.Equal(48, saved.Size.Width); Assert.Equal(64, saved.Size.Height); }
                Assert.NotEqual(hash, SHA256.HashData(File.ReadAllBytes(source)));

                // The close question names the overwrite, so its Save writes the original without a second question.
                await Click(Find<Button>(editor, "EditorRotateRight")); await Size(editor, 64, 48);
                editor.Close(); dialog = await Dialog(editor);
                Assert.Contains("원본 파일을 덮어쓰며", Find<TextBlock>(dialog, "ChoiceMessage").Text);
                await Click(Find<Button>(dialog, "ChoiceButton0")); await ViewerUi.Until(() => !editor.IsVisible);
                using (var saved = ImageDecoder.Decode(source, TestContext.Current.CancellationToken))
                { Assert.Equal(64, saved.Size.Width); Assert.Equal(48, saved.Size.Height); }
                await ViewerUi.Until(() => owner.Title == "a.bmp - Picvium" && ViewerUi.Control<TextBlock>(owner, "DimensionsInfo").Text!.StartsWith("64 × 48"));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });
}
