using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Picvium.App.Localization;
using Picvium.Core.Localization;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorInteractionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-editor-interaction-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Source()
    {
        var path = Path.Combine(_folder, "source.bmp"); File.Copy(ViewerUi.Fixture("pillow.bmp"), path); return path;
    }
    private static byte[] Pixel(EditorWindow editor) => ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor, "EditorImage").Source), 5, 5);
    private static async Task Choose(EditorWindow editor, int choice)
    {
        await ViewerUi.Until(() => editor.OwnedWindows.Count == 1);
        await Click(Find<Button>(editor.OwnedWindows.Single(), "ChoiceButton" + choice));
        await ViewerUi.Until(() => editor.OwnedWindows.Count == 0);
    }

    [Fact]
    public Task LiveLanguageSwitchKeepsAdjustmentResizeAndCropInputs()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner);
                await Select(editor, "Brightness"); Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
                await ViewerUi.Until(() => Pixel(editor) is [255, 51, 51, 255]);
                foreach (var language in Languages.Supported)
                {
                    Find<ComboBox>(editor, "EditorLanguageBox").SelectedItem = language;
                    await ViewerUi.Until(() => LanguageService.Current == language.Code);
                    Assert.Equal(20, Find<NumericUpDown>(editor, "EditorValueBrightness").Value);
                    Assert.Equal([255, 51, 51, 255], Pixel(editor)); Assert.StartsWith("*", editor.Title!);
                }
                await Click(Find<Button>(editor, "EditorCancelToolButton"));
                await Select(editor, "Resize");
                Find<CheckBox>(editor, "EditorResizeKeepRatio").IsChecked = false;
                Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 37;
                Find<NumericUpDown>(editor, "EditorResizeHeight").Value = 29;
                foreach (var language in Languages.Supported)
                {
                    Find<ComboBox>(editor, "EditorLanguageBox").SelectedItem = language;
                    await ViewerUi.Until(() => LanguageService.Current == language.Code);
                    Assert.Equal(37, Find<NumericUpDown>(editor, "EditorResizeWidth").Value);
                    Assert.Equal(29, Find<NumericUpDown>(editor, "EditorResizeHeight").Value);
                    Assert.False(Find<CheckBox>(editor, "EditorResizeKeepRatio").IsChecked);
                }
                await Select(editor, "Crop");
                Find<NumericUpDown>(editor, "EditorCropX").Value = 4;
                Find<NumericUpDown>(editor, "EditorCropY").Value = 3;
                Find<NumericUpDown>(editor, "EditorCropWidth").Value = 20;
                Find<NumericUpDown>(editor, "EditorCropHeight").Value = 15;
                foreach (var language in Languages.Supported)
                {
                    Find<ComboBox>(editor, "EditorLanguageBox").SelectedItem = language;
                    await ViewerUi.Until(() => LanguageService.Current == language.Code);
                    Assert.Equal(4, Find<NumericUpDown>(editor, "EditorCropX").Value);
                    Assert.Equal(3, Find<NumericUpDown>(editor, "EditorCropY").Value);
                    Assert.Equal(20, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
                    Assert.Equal(15, Find<NumericUpDown>(editor, "EditorCropHeight").Value);
                }
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });

    [Fact]
    public Task SwitchingToolsOffersApplyDiscardAndCancelWithoutLosingTheDraft()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner);
                await Select(editor, "Brightness"); Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
                await ViewerUi.Until(() => Pixel(editor) is [255, 51, 51, 255]);
                await Click(Find<Button>(editor, "EditorBackButton")); await Choose(editor, 2);
                Assert.Equal(20, Find<NumericUpDown>(editor, "EditorValueBrightness").Value);
                await Click(Find<Button>(editor, "EditorBackButton")); await Choose(editor, 1);
                await ViewerUi.Until(() => Pixel(editor) is [255, 0, 0, 255]);
                Assert.False(Find<Button>(editor, "EditorUndoButton").IsEnabled);
                await Select(editor, "Brightness"); Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
                await Click(Find<Button>(editor, "EditorBackButton")); await Choose(editor, 0);
                await ViewerUi.Until(() => Find<Button>(editor, "EditorUndoButton").IsEnabled && Pixel(editor) is [255, 51, 51, 255]);
                await Click(Find<Button>(editor, "EditorUndoButton"));
                await ViewerUi.Until(() => Pixel(editor) is [255, 0, 0, 255]);
                Assert.False(Find<Button>(editor, "EditorUndoButton").IsEnabled);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task CropMoveAndCornerStayInsideTheImageAndMatchExportedPixels()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner); await Select(editor, "Crop");
                Find<NumericUpDown>(editor, "EditorCropX").Value = 12;
                Find<NumericUpDown>(editor, "EditorCropY").Value = 4;
                Find<NumericUpDown>(editor, "EditorCropWidth").Value = 40;
                Find<NumericUpDown>(editor, "EditorCropHeight").Value = 40;
                var viewport = Find<Border>(editor, "EditorViewport");
                ViewerUi.Drag(viewport, new(100, 100));
                Assert.Equal(24, Find<NumericUpDown>(editor, "EditorCropX").Value);
                Assert.Equal(8, Find<NumericUpDown>(editor, "EditorCropY").Value);
                var image = Find<Image>(editor, "EditorImage");
                var left = (viewport.Bounds.Width - image.Width) / 2;
                var top = (viewport.Bounds.Height - image.Height) / 2;
                var scale = image.Width / 64;
                ViewerUi.Drag(viewport, new(12 * scale, 12 * scale), new(left + 24 * scale, top + 8 * scale));
                Assert.Equal(36, Find<NumericUpDown>(editor, "EditorCropX").Value);
                Assert.Equal(20, Find<NumericUpDown>(editor, "EditorCropY").Value);
                Assert.Equal(28, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
                Assert.Equal(28, Find<NumericUpDown>(editor, "EditorCropHeight").Value);
                await Click(Find<Button>(editor, "EditorApplyCrop"));
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
                var output = Path.Combine(_folder, "crop.png"); Assert.True(await editor.SaveEditorToAsync(output));
                using var decoded = ImageDecoder.Decode(output, TestContext.Current.CancellationToken);
                Assert.Equal(28, decoded.Size.Width); Assert.Equal(28, decoded.Size.Height);
                Assert.Equal([255, 255, 255, 255], Pixel(editor)); // original (41,25), lower-right white quadrant
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task SamplePhotoAdjustsAtProxySizeAndExportsFullResolutionWithoutChangingTheSource()
        => ViewerUi.Run(async () =>
        {
            var source = Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", "SAMPLE_01.jpg");
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner); await Select(editor, "WhiteBalance");
                Find<NumericUpDown>(editor, "EditorValueTemperature").Value = 25;
                Find<NumericUpDown>(editor, "EditorValueTint").Value = -10;
                await Click(Find<Button>(editor, "EditorApplyButton"));
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
                Assert.Equal(1600, Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor, "EditorImage").Source).PixelSize.Width);
                ViewerUi.SaveFrame(editor, "editor-sample-whitebalance");
                var output = Path.Combine(_folder, "sample-edited.png"); Assert.True(await editor.SaveEditorToAsync(output));
                using var decoded = ImageDecoder.Decode(output, TestContext.Current.CancellationToken);
                Assert.Equal(4912, decoded.Size.Width); Assert.Equal(3264, decoded.Size.Height);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                editor.Close();
                await ViewerUi.Until(() => owner.Title?.StartsWith("sample-edited.png", StringComparison.Ordinal) == true);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });
}
