using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Picvium.Core.Commands;
using Picvium.Core.Editing;
using Picvium.Core.Settings;
using Picvium.App.Platform;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorRegionUiTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-region-ui-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private static T Field<T>(EditorWindow editor, string name) => (T)typeof(EditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
    private static async Task Preview(EditorWindow editor)
    {
        await ViewerUi.Until(() => Field<object?>(editor, "_previewRequest") is null && Field<EditorPreview?>(editor, "_draftPreview") is not null);
    }
    private async Task<string> Source()
    {
        var target = Path.Combine(_folder, "source.png");
        await ImageEncoder.SaveAsync(ViewerUi.Fixture("pillow.bmp"), null, [ImageEdit.Resize(new(320, 240), ResizeFilter.Nearest)], target,
            ImageEncoder.ForExtension("png")!, 0, TestContext.Current.CancellationToken);
        return target;
    }
    private static void Region(EditorWindow editor)
    {
        Find<NumericUpDown>(editor, "EditorRegionX").Value = 100;
        Find<NumericUpDown>(editor, "EditorRegionY").Value = 60;
        Find<NumericUpDown>(editor, "EditorRegionWidth").Value = 120;
        Find<NumericUpDown>(editor, "EditorRegionHeight").Value = 120;
        Find<NumericUpDown>(editor, "EditorValueRegionStrength").Value = 20;
    }

    [Theory]
    [InlineData("Mosaic")]
    [InlineData("RegionBlur")]
    public Task RegionDraftsPreserveOutsideSupportResetHistoryAndActuallySave(string tool) => ViewerUi.Run(async () =>
    {
        var source = await Source(); var hash = SHA256.HashData(File.ReadAllBytes(source));
        var owner = ViewerUi.Show(); EditorWindow? editor = null;
        try
        {
            await ViewerUi.Open(owner, source); editor = await Open(owner);
            await Select(editor, tool);
            Assert.False(Find<Button>(editor, "EditorApplyButton").IsEnabled);
            var strength = Find<NumericUpDown>(editor, "EditorValueRegionStrength");
            var slider = Find<Slider>(editor, "EditorSliderRegionStrength");
            Assert.Equal(1m, strength.Minimum); Assert.Equal(20m, strength.Maximum); Assert.Equal(10m, strength.Value);
            Assert.Equal(1, slider.Minimum); Assert.Equal(20, slider.Maximum); Assert.Equal(10, slider.Value);
            strength.Value = 0;
            Assert.Equal(1m, strength.Value); Assert.Equal(1, slider.Value);
            slider.Value = 100;
            Assert.Equal(20m, strength.Value); Assert.Equal(20, slider.Value);
            PointerEventArgs? pointer = null;
            slider.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            await Click(slider);
            Assert.NotNull(pointer);
            slider.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, pointer));
            Assert.Equal(10m, strength.Value); Assert.Equal(10, slider.Value);
            var original = Field<EditorPreview>(editor, "_basis").Bgra.ToArray();
            Region(editor); await Preview(editor);
            var draft = Field<EditorPreview>(editor, "_draftPreview").Bgra.ToArray();
            Assert.NotEqual(original, draft);
            for (var y = 0; y < 240; y++) for (var x = 0; x < 320; x++)
                if (x < 100 || x >= 220 || y < 60 || y >= 180)
                    Assert.Equal(original.AsSpan((y * 320 + x) * 4, 4).ToArray(), draft.AsSpan((y * 320 + x) * 4, 4).ToArray());
            ViewerUi.SaveFrame(editor, "editor-region-" + tool);
            await Click(Find<Button>(editor, "EditorResetButton"));
            Assert.Null(Field<ImageEdit?>(editor, "_effectDraft"));
            Assert.Equal(10m, Find<NumericUpDown>(editor, "EditorValueRegionStrength").Value);
            Assert.Equal(10, Find<Slider>(editor, "EditorSliderRegionStrength").Value);
            Region(editor); await Preview(editor);
            await Click(Find<Button>(editor, "EditorApplyButton"));
            await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
            Assert.False(Find<Button>(editor, "EditorApplyButton").IsEnabled);
            Assert.Equal(draft, Field<EditorPreview>(editor, "_basis").Bgra);
            await Click(Find<Button>(editor, "EditorUndoButton"));
            await ViewerUi.Until(() => Field<EditorPreview>(editor, "_basis").Bgra.SequenceEqual(original));
            await Click(Find<Button>(editor, "EditorRedoButton"));
            await ViewerUi.Until(() => Field<EditorPreview>(editor, "_basis").Bgra.SequenceEqual(draft));
            var output = Path.Combine(_folder, tool + ".png");
            Assert.True(await editor.SaveEditorToAsync(output));
            await using var session = await ImageEditorSession.CreateAsync(output, null, TestContext.Current.CancellationToken);
            var saved = (await session.RenderAsync([], TestContext.Current.CancellationToken)).Bgra;
            Assert.Equal(draft.Length, saved.Length);
            // The fixture is 8-bit: the PNG encoder can quantize an intermediate Q16 sample one level differently.
            for (var i = 0; i < draft.Length; i++) Assert.InRange(Math.Abs(draft[i] - saved[i]), 0, 1);
            Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
        }
        finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
        return 0;
    });

    [Fact]
    public Task NumericSelectionMoveCornerZoomAndCollapsedPanelKeepSourceCoordinates() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show(); EditorWindow? editor = null;
        try
        {
            await ViewerUi.Open(owner, await Source()); editor = await Open(owner); await Select(editor, "Mosaic");
            await Click(Find<Button>(editor, "EditorZoomInButton")); await ViewerUi.Settle();
            var viewport = Find<Border>(editor, "EditorViewport");
            var image = Find<Image>(editor, "EditorImage");
            var top = image.TranslatePoint(new Point(), viewport)!.Value;
            var scale = image.Bounds.Width / 320;
            // A manually entered area remains a draft with draggable handles. New freehand rectangles
            // are committed on release and covered by EditorPointerWorkflowTests.
            Find<NumericUpDown>(editor, "EditorRegionX").Value = 40;
            Find<NumericUpDown>(editor, "EditorRegionY").Value = 30;
            Find<NumericUpDown>(editor, "EditorRegionWidth").Value = 120;
            Find<NumericUpDown>(editor, "EditorRegionHeight").Value = 90;
            await Preview(editor);
            Assert.True(Find<Button>(editor, "EditorApplyButton").IsVisible);
            Assert.Equal(40, Find<NumericUpDown>(editor, "EditorRegionX").Value);
            Assert.Equal(120, Find<NumericUpDown>(editor, "EditorRegionWidth").Value);
            ViewerUi.Drag(viewport, new Vector(20 * scale, 10 * scale), top + new Vector(100 * scale, 70 * scale));
            await Preview(editor);
            Assert.Equal(60, Find<NumericUpDown>(editor, "EditorRegionX").Value);
            var frame = Find<Avalonia.Controls.Shapes.Rectangle>(editor, "EditorCropFrame");
            var corner = frame.TranslatePoint(new Point(frame.Width, frame.Height), viewport)!.Value;
            ViewerUi.Drag(viewport, new Vector(20 * scale, 20 * scale), corner); await Preview(editor);
            Assert.Equal(140, Find<NumericUpDown>(editor, "EditorRegionWidth").Value);
            var edit = Field<ImageEdit>(editor, "_effectDraft");
            await Click(Find<Avalonia.Controls.Primitives.ToggleButton>(editor, "EditorPanelToggle"));
            editor.Width = 640; await ViewerUi.Settle();
            await Click(Find<Avalonia.Controls.Primitives.ToggleButton>(editor, "EditorPanelToggle"));
            Assert.Equal(edit, Field<ImageEdit>(editor, "_effectDraft"));
            ViewerUi.SaveFrame(editor, "editor-region-collapsed-restored");
        }
        finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
        return 0;
    });

    [Fact]
    public Task MosaicIsAnOptionalThemedToolbarCommandThatOpensTheRealTool() => ViewerUi.Run(async () =>
    {
        var paths = ViewerUi.UserPaths(Path.Combine(_folder, "preferences"));
        var owner = ViewerUi.Show(); EditorWindow? editor = null;
        try
        {
            await owner.InitializePreferencesAsync(paths); await owner.IconThemeLoading!;
            await ViewerUi.Open(owner, await Source());
            Assert.DoesNotContain("edit.mosaic", ToolbarLayout.DefaultIds);
            await Click(ViewerUi.Control<Button>(owner, "ToolbarCustomizeButton"));
            await ViewerUi.Until(() => owner.OwnedWindows.Count == 1);
            var dialog = owner.OwnedWindows.Single();
            var available = Find<ListBox>(dialog, "ToolbarAvailable"); available.SelectedItem = "edit.mosaic";
            await Click(Find<Button>(dialog, "ToolbarAdd")); await Click(Find<Button>(dialog, "ToolbarApply"));
            await ViewerUi.Until(() => owner.OwnedWindows.Count == 0);
            var mosaic = Find<Button>(owner, "MosaicButton");
            Assert.IsType<Image>(mosaic.Content);
            ViewerUi.SaveFrame(owner, "toolbar-optional-mosaic");
            await Click(mosaic);
            await ViewerUi.Until(() => ViewerUi.Control<Border>(owner, "QuickEditHost").IsVisible);
            Assert.Empty(owner.OwnedWindows.OfType<EditorWindow>());
            Assert.NotNull(Find<NumericUpDown>(owner, "QuickMosaicStrength"));
            // The mosaic applies when a drag is released (D-175): there is no separate Apply button, and nothing to save yet.
            Assert.Equal(Picvium.App.Localization.L.T("viewer.mosaicHint"), Find<TextBlock>(owner, "QuickEditHint").Text);
            Assert.False(Find<Button>(owner, "QuickSave").IsEnabled);
        }
        finally
        {
            if (editor is not null) await CloseDiscard(editor);
            owner.Close(); await ViewerUi.Until(() => !owner.IsVisible);
        }
        return 0;
    });

    [Theory]
    [InlineData("Blur", "가우시안")]
    [InlineData("Clarity", "질감")]
    [InlineData("Mosaic", "모자이크")]
    public Task ToolHelpIsOnTheRightAndOpensOnHoverFocusAndClick(string tool, string expected) => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show(); EditorWindow? editor = null;
        try
        {
            await ViewerUi.Open(owner, await Source()); editor = await Open(owner); await Select(editor, tool);
            var info = Find<Button>(editor, "EditorToolInfo");
            var tip = Assert.IsType<ToolTip>(ToolTip.GetTip(info));
            var text = Assert.IsType<TextBlock>(tip.Content); Assert.Contains(expected, text.Text);
            Assert.True(info.TranslatePoint(new Point(), editor)!.Value.X > Find<Border>(editor, "EditorSelectedTool").TranslatePoint(new Point(), editor)!.Value.X);
            ViewerUi.PointerInput(info, Avalonia.Input.Raw.RawPointerEventType.Move);
            await ViewerUi.Until(() => ToolTip.GetIsOpen(info));
            await ViewerUi.Until(() => tip.Opacity >= .99);
            Assert.Equal(Color.Parse("#F0F2F5"), Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground).Color);
            Assert.Equal(Color.Parse("#363D45"), Assert.IsAssignableFrom<ISolidColorBrush>(tip.Background).Color);
            ViewerUi.SavePopupOf(text, "editor-help-" + tool);
            ToolTip.SetIsOpen(info, false);
            info.Focus(); await ViewerUi.Settle(); Assert.True(ToolTip.GetIsOpen(info));
            info.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(ToolTip.GetIsOpen(info));
            Assert.True(editor.IsVisible); Assert.Empty(editor.OwnedWindows);
            await Click(info); Assert.True(ToolTip.GetIsOpen(info));
            info.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.True(editor.IsVisible); Assert.False(ToolTip.GetIsOpen(info));
            info.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.True(ToolTip.GetIsOpen(info));
            Find<Button>(editor, "EditorBackButton").Focus(); await ViewerUi.Settle();
            Assert.False(ToolTip.GetIsOpen(info));
        }
        finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
        return 0;
    });
}
