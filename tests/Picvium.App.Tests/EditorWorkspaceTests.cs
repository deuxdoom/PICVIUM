using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorWorkspaceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-editor-workspace-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Source()
    {
        var path = Path.Combine(_folder, "source.bmp");
        File.Copy(ViewerUi.Fixture("pillow.bmp"), path);
        return path;
    }
    private static byte[] Pixel(EditorWindow editor)
        => ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor, "EditorImage").Source), 5, 5);
    private static void Compare(EditorWindow editor)
    {
        var before = Find<Button>(editor, "EditorBeforeButton");
        Assert.True(before.Focus());
        before.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Assert.Equal([255, 0, 0, 255], Pixel(editor));
    }

    [Fact]
    public Task CollapsedPanelPreservesCropCoordinatesAndExportsTheSelectedPixels()
        => ViewerUi.Run(async () =>
        {
            var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner);
                editor.Width = 640; editor.Height = 640; await Select(editor, "Crop");
                Find<NumericUpDown>(editor, "EditorCropWidth").Value = 20;
                Find<NumericUpDown>(editor, "EditorCropHeight").Value = 16;
                Find<NumericUpDown>(editor, "EditorCropX").Value = 4;
                Find<NumericUpDown>(editor, "EditorCropY").Value = 3;
                var panel = Find<Border>(editor, "EditorSidebar");
                var viewport = Find<Border>(editor, "EditorViewport");
                var toggle = Find<ToggleButton>(editor, "EditorPanelToggle");
                await ViewerUi.Settle();
                var width = viewport.Bounds.Width; var title = editor.Title;
                ViewerUi.SaveFrame(editor, "editor-panel-crop-open");
                await Click(toggle);
                Assert.False(panel.IsVisible); Assert.False(toggle.IsChecked);
                Assert.True(viewport.Bounds.Width > width + 240);
                Assert.Equal(title, editor.Title);
                Assert.True(Find<Canvas>(editor, "EditorCropOverlay").IsVisible);
                ViewerUi.SaveFrame(editor, "editor-panel-crop-collapsed");
                await Click(toggle);
                Assert.True(panel.IsVisible); Assert.True(toggle.IsChecked);
                Assert.Equal(4, Find<NumericUpDown>(editor, "EditorCropX").Value);
                Assert.Equal(3, Find<NumericUpDown>(editor, "EditorCropY").Value);
                Assert.Equal(20, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
                Assert.Equal(16, Find<NumericUpDown>(editor, "EditorCropHeight").Value);
                var output = Path.Combine(_folder, "crop.png");
                Assert.True(await editor.SaveEditorToAsync(output));
                using var decoded = ImageDecoder.Decode(output, TestContext.Current.CancellationToken);
                Assert.Equal(20, decoded.Size.Width); Assert.Equal(16, decoded.Size.Height);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task HiddenAdjustmentSurvivesWindowResizingAndStillCreatesOneUndoStep()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner);
                editor.Width = 640; editor.Height = 480; await ViewerUi.Settle(); await Select(editor, "Brightness");
                var value = Find<NumericUpDown>(editor, "EditorValueBrightness"); value.Value = 20;
                await ViewerUi.Until(() => Pixel(editor) is [255, 51, 51, 255]);
                var toggle = Find<ToggleButton>(editor, "EditorPanelToggle");
                await Click(toggle);
                foreach (var width in new[] { 1280, 640 })
                {
                    editor.Width = width; await ViewerUi.Settle();
                    Assert.False(Find<Border>(editor, "EditorSidebar").IsVisible);
                    Assert.Equal(20, value.Value); Assert.Equal([255, 51, 51, 255], Pixel(editor));
                }
                ViewerUi.SaveFrame(editor, "editor-panel-draft-collapsed-minimum");
                await Click(toggle);
                Assert.Same(value, Find<NumericUpDown>(editor, "EditorValueBrightness"));
                await Click(Find<Button>(editor, "EditorApplyButton"));
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
                await Click(Find<Button>(editor, "EditorUndoButton"));
                await ViewerUi.Until(() => Pixel(editor) is [255, 0, 0, 255]);
                Assert.False(Find<Button>(editor, "EditorUndoButton").IsEnabled);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task ComparisonRestoresEditedPixelsWhenKeyboardFocusLeavesTheButton()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner); await Select(editor, "Brightness");
                Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
                await ViewerUi.Until(() => Pixel(editor) is [255, 51, 51, 255]);
                var title = editor.Title;
                Compare(editor);
                Assert.True(Find<Button>(editor, "EditorDoneButton").Focus());
                await ViewerUi.Settle();
                Assert.Equal([255, 51, 51, 255], Pixel(editor)); Assert.Equal(title, editor.Title);
                Assert.Equal(20, Find<NumericUpDown>(editor, "EditorValueBrightness").Value);
                ViewerUi.SaveFrame(editor, "editor-compare-focus-restored");
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact(Explicit = true)]
    public Task ComparisonRestoresEditedPixelsWhenAnotherDesktopWindowActivates()
        => ViewerUi.Run(async () =>
        {
            Assert.True(ViewerUi.NativeDesktop, "This check needs the actual desktop backend.");
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            var other = new Window { Width = 320, Height = 200, Title = "Picvium editor activation verification" };
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner); await Select(editor, "Brightness");
                Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
                await ViewerUi.Until(() => Pixel(editor) is [255, 51, 51, 255]);
                Compare(editor);
                other.Show(); other.Activate();
                await ViewerUi.Until(() => other.IsActive && !editor.IsActive);
                Assert.Equal([255, 51, 51, 255], Pixel(editor));
                other.Close(); editor.Activate(); await ViewerUi.Settle();
                ViewerUi.SaveFrame(editor, "editor-compare-deactivation-restored");
            }
            finally { other.Close(); if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });
}
