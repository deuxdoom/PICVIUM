using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Picvium.Core.Editing;
using static Picvium.App.Tests.EditorWindowTests;
using PixelRect = Picvium.Core.Imaging.PixelRect;

namespace Picvium.App.Tests;

public sealed class EditorPointerWorkflowTests
{
    private static T Field<T>(EditorWindow editor, string name) =>
        (T)typeof(EditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;

    private static Task WithTool(string tool, Func<EditorWindow, Border, Task> inspect) => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show();
        EditorWindow? editor = null;
        try
        {
            await ViewerUi.Open(owner, ViewerUi.Fixture("pillow.bmp"));
            editor = await Open(owner);
            await Select(editor, tool);
            await inspect(editor, Find<Border>(editor, "EditorViewport"));
        }
        finally
        {
            if (editor is not null) await CloseDiscard(editor);
            owner.Close();
        }
        return 0;
    });

    private static void Down(Border viewport, Point position)
        => ViewerUi.PointerInput(viewport, RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton, position);
    private static void Move(Border viewport, Point position)
        => ViewerUi.PointerInput(viewport, RawPointerEventType.Move, RawInputModifiers.LeftMouseButton, position);
    private static void Up(Border viewport, Point position)
        => ViewerUi.PointerInput(viewport, RawPointerEventType.LeftButtonUp, position: position);

    [Theory]
    [InlineData("Mosaic", EditKind.Mosaic)]
    [InlineData("RegionBlur", EditKind.RegionBlur)]
    public Task ZoomedDragsCommitOnlyOnReleaseAndPreservePositionStrengthAndUndo(string tool, EditKind kind)
        => WithTool(tool, async (editor, viewport) =>
        {
            editor.Width = editor.Height = 640;
            await ViewerUi.Settle();
            var image = Find<Image>(editor, "EditorImage");
            var pan = Assert.IsType<TranslateTransform>(Find<Border>(editor, "EditorImageSurface").RenderTransform);
            var history = Field<EditHistory>(editor, "_edits");
            var strength = Find<NumericUpDown>(editor, "EditorValueRegionStrength");
            strength.Value = 19;
            Assert.Null(Field<object?>(editor, "_previewRequest"));
            Assert.False(Find<Button>(editor, "EditorZoomOutButton").IsEnabled);
            ViewerUi.Key(editor, Key.NumPad1, KeyModifiers.Control);
            ViewerUi.Wheel(viewport, .5);
            Assert.Equal(1, Field<double>(editor, "_editorZoom"));
            ViewerUi.Wheel(viewport, .5);
            Assert.Equal(1.25, Field<double>(editor, "_editorZoom"));
            ViewerUi.Key(editor, Key.OemPlus, KeyModifiers.Control | KeyModifiers.Shift);
            Assert.Equal(1.5, Field<double>(editor, "_editorZoom"));
            // At 150% scaling a 48px image still fits vertically at 16x. Ensure both axes can pan.
            for (var i = 0; i < 8; i++) ViewerUi.Key(editor, Key.Add, KeyModifiers.Control);
            await ViewerUi.Settle();
            Assert.Equal(24, Field<double>(editor, "_editorZoom"));
            ViewerUi.Wheel(viewport, .25, RawInputModifiers.Shift);
            Assert.Equal(12, pan.Y, 3);
            var center = new Rect(viewport.Bounds.Size).Center;
            var end = center + new Vector(12, -8);
            ViewerUi.PointerInput(viewport, RawPointerEventType.MiddleButtonDown, RawInputModifiers.MiddleMouseButton, center);
            ViewerUi.PointerInput(viewport, RawPointerEventType.Move, RawInputModifiers.MiddleMouseButton, end);
            ViewerUi.PointerInput(viewport, RawPointerEventType.MiddleButtonUp, position: end);
            Assert.Equal(12, pan.X, 3); Assert.Equal(4, pan.Y, 3);
            Point At(double x, double y) => image.TranslatePoint(new Point(x * image.Bounds.Width / 64, y * image.Bounds.Height / 48), viewport)!.Value;
            var first = At(25.25, 19.25); var last = At(38.75, 28.75);
            Down(viewport, first); Move(viewport, center);
            Assert.True(Find<Rectangle>(editor, "EditorCropFrame").IsVisible);
            Assert.Null(Field<object?>(editor, "_previewRequest"));
            Assert.Null(Field<ImageEdit?>(editor, "_effectDraft"));
            Assert.Empty(history.Edits);
            ViewerUi.Key(editor, Key.NumPad0, KeyModifiers.Control);
            Assert.Equal(24, Field<double>(editor, "_editorZoom"));
            Up(viewport, last);
            await ViewerUi.Until(() => !Field<bool>(editor, "_busy"));
            var edit = Assert.Single(history.Edits);
            Assert.Equal(kind, edit.Kind);
            Assert.Equal(new RegionEffectSettings(new PixelRect(25, 19, 14, 10), 19), edit.Region);
            Assert.False(Find<Rectangle>(editor, "EditorCropFrame").IsVisible);
            Assert.False(Find<Button>(editor, "EditorApplyButton").IsVisible);
            Assert.Equal(19, Find<NumericUpDown>(editor, "EditorValueRegionStrength").Value);
            ViewerUi.Drag(viewport, first - last, last);
            await ViewerUi.Until(() => !Field<bool>(editor, "_busy"));
            Assert.Equal(2, history.Edits.Count); Assert.Equal(edit, history.Edits[1]);
            ViewerUi.Key(editor, Key.Z, KeyModifiers.Control);
            await ViewerUi.Until(() => !Field<bool>(editor, "_busy"));
            Assert.Single(history.Edits);
            ViewerUi.Key(editor, Key.Z, KeyModifiers.Control | KeyModifiers.Shift);
            await ViewerUi.Until(() => !Field<bool>(editor, "_busy"));
            Assert.Equal(2, history.Edits.Count);
            Assert.Equal(24, Field<double>(editor, "_editorZoom"));
            Assert.Equal(12, pan.X, 3); Assert.Equal(4, pan.Y, 3);
            ViewerUi.SaveFrame(editor, "editor-repeated-" + tool);
            ViewerUi.Key(editor, Key.NumPad0, KeyModifiers.Control);
            Assert.True(Field<bool>(editor, "_editorFit"));
        });

    [Fact]
    public Task MarginClicksJitterReversedDragsEscapeAndLostCaptureLeaveNoMosaic() => WithTool("Mosaic", (editor, viewport) =>
    {
        var center = new Rect(viewport.Bounds.Size).Center;
        var end = center + new Vector(11, 9);
        ViewerUi.Drag(viewport, new(2, 2));
        ViewerUi.Drag(viewport, center - new Point(2, 2), new Point(2, 2));
        Down(viewport, center); Move(viewport, end); Up(viewport, center);
        Down(viewport, center); Move(viewport, end); ViewerUi.Key(editor, Key.Escape); Up(viewport, end);
        Assert.True(editor.IsVisible); Assert.Empty(editor.OwnedWindows);
        Down(viewport, center); Move(viewport, end);
        Field<IPointer>(editor, "_editorPointer").Capture(null);
        Up(viewport, end);
        Assert.Empty(Field<EditHistory>(editor, "_edits").Edits);
        Assert.False(Find<Rectangle>(editor, "EditorCropFrame").IsVisible);
        Assert.False(Find<Button>(editor, "EditorUndoButton").IsEnabled);
        Assert.False(editor.Title!.StartsWith('*'));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("RedEye")]
    [InlineData("SpotRepair")]
    [InlineData("Annotation")]
    public Task LostCaptureRollsBackOnlyTheInterruptedStroke(string tool) => WithTool(tool, (editor, viewport) =>
    {
        if (tool == "SpotRepair") Find<CheckBox>(editor, "EditorLocalSampleMode").IsChecked = false;
        var center = new Rect(viewport.Bounds.Size).Center;
        var end = center + new Vector(10, 6);
        ViewerUi.Drag(viewport, new Vector(-7, -4));
        var previous = Assert.IsType<ImageEdit>(Field<ImageEdit?>(editor, "_effectDraft"));
        Down(viewport, end); Move(viewport, center);
        Assert.NotEqual(previous, Field<ImageEdit?>(editor, "_effectDraft"));
        Field<IPointer>(editor, "_editorPointer").Capture(null);
        Up(viewport, center);
        Assert.Equal(previous, Field<ImageEdit?>(editor, "_effectDraft"));
        return Task.CompletedTask;
    });

    [Fact]
    public Task UndoCancelsAnUnappliedCropBeforeTouchingPriorHistory() => WithTool("Rotate", async (editor, viewport) =>
    {
        await Click(Find<Button>(editor, "EditorRotateRight"));
        await ViewerUi.Until(() => !Field<bool>(editor, "_busy"));
        await Select(editor, "Crop");
        Find<NumericUpDown>(editor, "EditorCropWidth").Value = 24;
        var center = new Rect(viewport.Bounds.Size).Center;
        Down(viewport, center); Move(viewport, center + new Vector(10, 11));
        ViewerUi.Key(editor, Key.Escape); Up(viewport, center);
        Assert.Equal(24, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
        ViewerUi.Key(editor, Key.Z, KeyModifiers.Control);
        Assert.Equal(48, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
        Assert.False(Find<Button>(editor, "EditorApplyCrop").IsEnabled);
        Assert.Single(Field<EditHistory>(editor, "_edits").Edits);
    });

    [Fact]
    public Task ActionsWithoutAChangeOrPickedColorStayDisabled() => WithTool("Eyedropper", async (editor, viewport) =>
    {
        var copy = Find<Button>(editor, "EditorCopyColor");
        Assert.False(copy.IsEnabled);
        ViewerUi.Drag(viewport, default);
        Assert.True(copy.IsEnabled);
        await Select(editor, "Resize");
        var resize = Find<Button>(editor, "EditorApplyResize");
        Assert.False(resize.IsEnabled);
        Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 32;
        Assert.True(resize.IsEnabled);
        Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 64;
        Assert.False(resize.IsEnabled);
        await Select(editor, "Brightness");
        var apply = Find<Button>(editor, "EditorApplyButton");
        Assert.False(apply.IsEnabled);
        Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
        Assert.True(apply.IsEnabled);
        Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 0;
        Assert.False(apply.IsEnabled);
    });
}
