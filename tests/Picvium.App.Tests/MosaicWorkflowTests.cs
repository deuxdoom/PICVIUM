using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Picvium.Core.Editing;
using Picvium.Core.Viewing;
using static Picvium.App.Tests.EditorWindowTests;
using PixelRect = Picvium.Core.Imaging.PixelRect;

namespace Picvium.App.Tests;

public sealed class MosaicWorkflowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-mosaic-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private async Task<string> OpenZoomed(MainWindow window)
    {
        var source = Path.Combine(_root, "first.bmp");
        File.Copy(ViewerUi.Fixture("pillow.bmp"), source);
        File.Copy(source, Path.Combine(_root, "second.bmp"));
        await ViewerUi.Open(window, source);
        await ViewerUi.Until(() => window.Actions.CanExecute("nav.next"));
        while (window.Actions.CanExecute("view.zoomIn"))
            Assert.True(await window.Actions.ExecuteAsync("view.zoomIn"));
        await ViewerUi.Settle();
        ViewerUi.Drag(ViewerUi.Control<Border>(window, "ViewerHost"), new Vector(-42, 31));
        Assert.Equal(32, ViewerUi.Field<double>(window, "_zoom"));
        Assert.Equal(new DipVector(-42, 31), ViewerUi.Field<DipVector>(window, "_offset"));
        return source;
    }

    private static void CheckView(MainWindow window, double x = -42, double y = 31)
    {
        Assert.False(ViewerUi.Field<bool>(window, "_fitMode"));
        Assert.Equal(32, ViewerUi.Field<double>(window, "_zoom"), 6);
        var offset = ViewerUi.Field<DipVector>(window, "_offset");
        Assert.Equal(x, offset.X, 5); Assert.Equal(y, offset.Y, 5);
    }

    [Fact]
    public Task ToolbarPreservesZoomPanAndMapsTheReleasePointThroughUndoRedoAndSave()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(800, 525, ["edit.mosaic", "view.zoomIn", "view.zoomOut"]);
            try
            {
                var source = await OpenZoomed(window);
                var mosaic = Find<Button>(window, "MosaicButton");
                await Click(mosaic);
                await ViewerUi.Until(() => ViewerUi.Field<bool>(window, "_quickMosaicMode"));
                await ViewerUi.Settle();
                CheckView(window);
                Assert.Contains("activeTool", mosaic.Classes);
                Assert.True(ViewerUi.Control<MenuItem>(window, "ContextMosaicMenu").IsChecked);
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var image = ViewerUi.Control<Image>(window, "Viewer");
                var history = ViewerUi.Field<EditHistory>(window, "_quickHistory");
                Point At(double x, double y) => image.TranslatePoint(
                    new Point(x * image.Bounds.Width / 64, y * image.Bounds.Height / 48), host)!.Value;
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton, At(36.75, 25.75));
                ViewerUi.PointerInput(host, RawPointerEventType.Move, RawInputModifiers.LeftMouseButton, At(34, 24));
                Assert.Empty(history.Edits);
                Assert.False(window.Actions.CanExecute("file.saveAs"));
                ViewerUi.Wheel(host, -1);
                CheckView(window);
                ViewerUi.SaveFrame(window, "mosaic-zoom-selection");
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonUp, position: At(30.25, 20.25));
                await ViewerUi.Until(() => !ViewerUi.Field<bool>(window, "_quickBusy"));
                Assert.Equal(new PixelRect(30, 20, 7, 6), Assert.Single(history.Edits).Region!.Area);
                CheckView(window);
                Assert.True(await window.Actions.ExecuteAsync("quick.undo"));
                Assert.Empty(history.Edits); CheckView(window);
                Assert.True(await window.Actions.ExecuteAsync("quick.redo"));
                Assert.Single(history.Edits); CheckView(window);
                var target = Path.Combine(_root, "result.png");
                Assert.True(await window.SaveToAsync(target));
                await ViewerUi.Settle();
                CheckView(window);
                Assert.Equal(File.ReadAllBytes(ViewerUi.Fixture("pillow.bmp")), File.ReadAllBytes(source));
                Assert.DoesNotContain("activeTool", mosaic.Classes);
            }
            finally { await ViewerQuickEditTests.Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task WheelAndMiddleDragStayOnThisFileAndInterruptedSelectionsAreIgnored()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(800, 525);
            try
            {
                var source = await OpenZoomed(window);
                Assert.True(await window.Actions.ExecuteAsync("edit.mosaic"));
                await ViewerUi.Settle();
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var center = new Point(host.Bounds.Width / 2, host.Bounds.Height / 2);
                var moved = center + new Vector(30, -15);
                ViewerUi.Wheel(host, -1);
                await ViewerUi.Settle();
                Assert.Equal(24, ViewerUi.Field<double>(window, "_zoom"));
                Assert.Equal(source, ViewerUi.Field<string>(window, "_shownPath"));
                ViewerUi.Wheel(host, 1);
                await ViewerUi.Settle();
                ViewerUi.PointerInput(host, RawPointerEventType.MiddleButtonDown, RawInputModifiers.MiddleMouseButton);
                ViewerUi.PointerInput(host, RawPointerEventType.Move, RawInputModifiers.MiddleMouseButton, moved);
                ViewerUi.PointerInput(host, RawPointerEventType.MiddleButtonUp, position: moved);
                CheckView(window, -12, 16);
                foreach (var interrupt in new[] { "escape", "capture", "return", "undo" })
                {
                    ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton);
                    ViewerUi.PointerInput(host, RawPointerEventType.Move, RawInputModifiers.LeftMouseButton, moved);
                    Assert.NotNull(ViewerUi.Field<PixelRect?>(window, "_quickSelection"));
                    if (interrupt == "capture") ViewerUi.Field<IPointer>(window, "_quickSelectionPointer").Capture(null);
                    if (interrupt == "escape") ViewerUi.Key(window, Key.Escape);
                    if (interrupt == "undo") ViewerUi.Key(window, Key.Z, KeyModifiers.Control);
                    ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonUp, position: interrupt == "return" ? center : moved);
                    Assert.Null(ViewerUi.Field<PixelRect?>(window, "_quickSelection"));
                    Assert.Empty(ViewerUi.Field<EditHistory>(window, "_quickHistory").Edits);
                    CheckView(window, -12, 16);
                }
                Assert.True(await window.Actions.ExecuteAsync("edit.flipHorizontal"));
                CheckView(window, 12, 16);
                Assert.True(await window.Actions.ExecuteAsync("edit.rotateCw"));
                CheckView(window, -16, 12);
                await ViewerQuickEditTests.Discard(window);
                await ViewerUi.Until(() => window.Actions.CanExecute("edit.mode"));
                CheckView(window, -12, 16);
            }
            finally { await ViewerQuickEditTests.Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task ViewerAndEditorShareManualZoomOnOpenAndAfterSave()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(800, 525); EditorWindow? editor = null;
            try
            {
                await OpenZoomed(window);
                Assert.True(await window.Actions.ExecuteAsync("edit.mosaic"));
                var opening = window.Actions.ExecuteAsync("edit.mode");
                await ViewerUi.Until(() => window.OwnedWindows.OfType<EditorWindow>().Any());
                editor = window.OwnedWindows.OfType<EditorWindow>().Single();
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
                await ViewerUi.Settle();
                var image = Find<Image>(editor, "EditorImage");
                Assert.Equal(64 * 32 / editor.RenderScaling, image.Width, 4);
                await Select(editor, "Mosaic");
                ViewerUi.SaveFrame(editor, "editor-zoom-mosaic");
                ViewerUi.Key(editor, Key.Subtract);
                Assert.Equal(64 * 24 / editor.RenderScaling, image.Width, 4);
                var target = Path.Combine(_root, "copy.png");
                Assert.True(await editor.SaveEditorToAsync(target));
                editor.Close(); await opening;
                await ViewerUi.Settle();
                Assert.Equal(target, ViewerUi.Field<string>(window, "_shownPath"));
                Assert.Equal(24, ViewerUi.Field<double>(window, "_zoom"), 6);
            }
            finally
            {
                if (editor is not null) await CloseDiscard(editor);
                await ViewerQuickEditTests.Discard(window); window.Close();
            }
            return 0;
        });

    [Fact]
    public Task LargePhotoContextMenuPreservesTheViewedRegionBeyondThePreviewResolution()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(1040, 720);
            try
            {
                var path = Path.Combine(ViewerUi.RepositoryRoot(), "SAMPLE", "SAMPLE_01.jpg");
                await ViewerUi.Open(window, path);
                ViewerUi.Key(window, Key.D1);
                for (var i = 0; i < 3; i++) ViewerUi.Key(window, Key.Add);
                await ViewerUi.Settle();
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                ViewerUi.Drag(host, new Vector(-120, -70));
                var pan = ViewerUi.Field<DipVector>(window, "_offset");
                Assert.Equal(new DipVector(-120, -70), pan);
                ViewerUi.RightClick(host);
                await ViewerUi.Settle();
                ViewerUi.Click(ViewerUi.Control<MenuItem>(window, "ContextMosaicMenu"));
                await ViewerUi.Field<Task>(window, "_quickOperation");
                await ViewerUi.Settle();
                Assert.True(ViewerUi.Field<bool>(window, "_quickMosaicMode"));
                Assert.Equal(2, ViewerUi.Field<double>(window, "_zoom"), 5);
                Assert.Equal(pan, ViewerUi.Field<DipVector>(window, "_offset"));
                var image = ViewerUi.Control<Image>(window, "Viewer");
                var preview = ViewerUi.Field<Picvium.Imaging.EditorPreview>(window, "_quickPreview");
                Assert.Equal(4912, preview.ImageSize.Width);
                Assert.True(preview.PixelSize.Width < preview.ImageSize.Width);
                Point At(double x, double y) => image.TranslatePoint(new Point(
                    x * image.Bounds.Width / preview.ImageSize.Width, y * image.Bounds.Height / preview.ImageSize.Height), host)!.Value;
                var from = At(2450.25, 1616.25);
                var to = At(2609.75, 1711.75);
                ViewerUi.Drag(host, to - from, from);
                await ViewerUi.Field<Task>(window, "_quickOperation");
                await ViewerUi.Settle();
                var edit = Assert.Single(ViewerUi.Field<EditHistory>(window, "_quickHistory").Edits);
                Assert.Equal(new PixelRect(2450, 1616, 160, 96), edit.Region!.Area);
                Assert.Equal(2, ViewerUi.Field<double>(window, "_zoom"), 5);
                Assert.Equal(pan, ViewerUi.Field<DipVector>(window, "_offset"));
                ViewerUi.SaveFrame(window, "mosaic-200-percent-photo");
                var output = Path.Combine(_root, "photo.bmp");
                Assert.True(await window.SaveToAsync(output));
                using var decoded = Picvium.Imaging.ImageDecoder.Decode(output, TestContext.Current.CancellationToken);
                Assert.Equal(preview.ImageSize, decoded.Size);
                Assert.Equal(2, ViewerUi.Field<double>(window, "_zoom"), 5);
            }
            finally { await ViewerQuickEditTests.Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task RefreshAfterDiscardingRotationKeepsTheOriginalPhotoAtTheSameZoomAndPan()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(800, 525);
            try
            {
                var source = await OpenZoomed(window);
                Assert.True(await window.Actions.ExecuteAsync("edit.rotateCw"));
                CheckView(window, -31, -42);
                var reload = window.Actions.ExecuteAsync("file.reload");
                await ViewerUi.Until(() => window.OwnedWindows.Count == 1);
                await Click(Find<Button>(window.OwnedWindows.Single(), "ChoiceButton1"));
                await reload;
                Assert.Equal(source, ViewerUi.Field<string>(window, "_shownPath"));
                Assert.False(ViewerUi.Control<Border>(window, "QuickEditHost").IsVisible);
                CheckView(window);
            }
            finally { await ViewerQuickEditTests.Discard(window); window.Close(); }
            return 0;
        });

    [Fact]
    public Task ClickInImageMarginDoesNotRefitOrCommit()
        => ViewerUi.Run(async () =>
        {
            var window = ViewerUi.Show(640, 400);
            try
            {
                await ViewerUi.Open(window, ViewerUi.Fixture("pillow.bmp"));
                ViewerUi.Key(window, Key.Add);
                Assert.True(await window.Actions.ExecuteAsync("edit.mosaic"));
                await ViewerUi.Settle();
                var host = ViewerUi.Control<Border>(window, "ViewerHost");
                var margin = new Point(10, 10);
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonDown, RawInputModifiers.LeftMouseButton, margin);
                ViewerUi.PointerInput(host, RawPointerEventType.LeftButtonUp, position: margin);
                Assert.Equal(1.25, ViewerUi.Field<double>(window, "_zoom"));
                Assert.Empty(ViewerUi.Field<EditHistory>(window, "_quickHistory").Edits);
                Assert.True(host.Bounds.Height >= 100);
            }
            finally { await ViewerQuickEditTests.Discard(window); window.Close(); }
            return 0;
        });
}
