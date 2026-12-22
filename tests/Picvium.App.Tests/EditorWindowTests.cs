using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Imaging;
using Picvium.Imaging.Platform;

namespace Picvium.App.Tests;

public sealed class EditorWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-editor-ui-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    internal static T Find<T>(Window window, string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private string Image()
    {
        var path = Path.Combine(_folder, "source.bmp"); File.Copy(ViewerUi.Fixture("pillow.bmp"), path, true); return path;
    }
    internal static async Task Click(Control control)
    { control.BringIntoView(); await ViewerUi.Settle(); ViewerUi.Click(control); await ViewerUi.Settle(); }
    internal static async Task<EditorWindow> Open(MainWindow owner)
    {
        await Click(ViewerUi.Control<Button>(owner, "EditorModeButton"));
        await ViewerUi.Until(() => owner.OwnedWindows.OfType<EditorWindow>().Any());
        var editor = owner.OwnedWindows.OfType<EditorWindow>().Single();
        await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
        return editor;
    }
    internal static async Task Select(EditorWindow editor, string tool)
    {
        if (Find<StackPanel>(editor, "EditorToolPanel").IsVisible) await Click(Find<Button>(editor, "EditorBackButton"));
        await Click(Find<Button>(editor, "EditorTool" + tool));
    }
    private static byte[] Pixel(EditorWindow editor) => ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor, "EditorImage").Source), 5, 5);
    internal static async Task CloseDiscard(EditorWindow editor)
    {
        if (!editor.IsVisible) return;
        editor.Close();
        await ViewerUi.Until(() => !editor.IsVisible || editor.OwnedWindows.Count != 0);
        if (editor.IsVisible) await Click(Find<Button>(editor.OwnedWindows.Single(), "ChoiceButton1"));
        await ViewerUi.Until(() => !editor.IsVisible);
    }

    [Fact]
    public Task DedicatedWindowPreviewsCoalescesUndoComparesAndActuallySavesWithoutChangingTheSource()
        => ViewerUi.Run(async () =>
        {
            var path = Image(); var hash = SHA256.HashData(File.ReadAllBytes(path));
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, path);
                Assert.False(ViewerUi.Control<MenuItem>(owner, "EditMenu").IsVisible);
                editor = await Open(owner);
                Assert.True(ViewerUi.Control<Button>(owner, "EditorModeButton").Bounds.Width > 0);
                Assert.NotSame(owner, editor); Assert.True(owner.IsVisible);
                Assert.Equal(36, Find<StackPanel>(editor, "EditorCatalog").GetVisualDescendants().OfType<Button>().Count(button => button.Name?.StartsWith("EditorTool", StringComparison.Ordinal) == true));
                await Select(editor, "Brightness");
                var value = Find<NumericUpDown>(editor, "EditorValueBrightness");
                foreach (var level in new[] { 5, 10, 15, 20 }) value.Value = level;
                await ViewerUi.Until(() => Pixel(editor) is [255, 51, 51, 255]);
                Assert.Equal([255, 0, 0, 255], ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(owner, "Viewer").Source), 5, 5));
                await Click(Find<Button>(editor, "EditorApplyButton"));
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled && Pixel(editor) is [255, 51, 51, 255]);
                await Click(Find<Button>(editor, "EditorUndoButton"));
                await ViewerUi.Until(() => Pixel(editor) is [255, 0, 0, 255]);
                Assert.False(Find<Button>(editor, "EditorUndoButton").IsEnabled);
                await Click(Find<Button>(editor, "EditorRedoButton"));
                await ViewerUi.Until(() => Pixel(editor) is [255, 51, 51, 255]);
                var before = Find<Button>(editor, "EditorBeforeButton");
                before.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
                Assert.Equal([255, 0, 0, 255], Pixel(editor));
                before.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Space });
                Assert.Equal([255, 51, 51, 255], Pixel(editor));
                var output = Path.Combine(_folder, "edited.png");
                Assert.True(await editor.SaveEditorToAsync(output));
                Assert.False(editor.Title!.StartsWith('*'));
                using (var decoded = ImageDecoder.Decode(output, TestContext.Current.CancellationToken)) Assert.Equal(ImageFileFormat.Png, decoded.Format);
                editor.Close();
                await ViewerUi.Until(() => owner.Title?.StartsWith("edited.png", StringComparison.Ordinal) == true);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("ja")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("ru")]
    public Task EveryLanguageHasRealToolsAndNarrowWindowInputsFit(string language)
        => ViewerUi.Run(async () =>
        {
            await LanguageService.ApplyAsync(language);
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Image()); editor = await Open(owner);
                editor.Width = 640; editor.Height = 640; await ViewerUi.Settle();
                ViewerUi.SaveFrame(editor, "editor-catalog-" + language);
                foreach (var tool in new[] { "Exposure", "Brightness", "Contrast", "Gamma", "Hue", "Saturation", "Lightness", "WhiteBalance", "Resize", "Rotate", "Flip", "Crop", "RedEye", "SpotRepair" })
                {
                    await Select(editor, tool);
                    var panel = Find<StackPanel>(editor, "EditorToolPanel");
                    Assert.True(panel.IsVisible);
                    foreach (var input in panel.GetVisualDescendants().OfType<NumericUpDown>())
                        Assert.True(input.Bounds.Width <= panel.Bounds.Width + 0.5, $"{language} {tool}: input {input.Name} too wide");
                    foreach (var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text)))
                    {
                        Assert.DoesNotContain("editor.", text.Text!);
                        if (text.TextWrapping == Avalonia.Media.TextWrapping.NoWrap && text.FindAncestorOfType<TextBox>() is null)
                            Assert.True(text.DesiredSize.Width - text.Margin.Left - text.Margin.Right <= text.Bounds.Width + 0.5,
                                $"{language} {tool}: '{text.Text}' clipped");
                    }
                    if (tool is "WhiteBalance" or "Resize" or "Crop" or "RedEye" or "SpotRepair") ViewerUi.SaveFrame(editor, $"editor-{tool}-{language}");
                    if (tool is "RedEye" or "SpotRepair")
                    {
                        Find<NumericUpDown>(editor, tool == "RedEye" ? "EditorValueRedThreshold" : "EditorValueLocalFeather").BringIntoView();
                        await ViewerUi.Settle(); ViewerUi.SaveFrame(editor, $"editor-{tool}-bottom-{language}");
                    }
                    if (tool == "Resize")
                    {
                        var filter = Find<ComboBox>(editor, "EditorResizeFilter"); filter.IsDropDownOpen = true;
                        await ViewerUi.Settle(); ViewerUi.SaveComboPopup(filter, "editor-filter-" + language);
                        Assert.Equal(4, filter.Items.Count);
                        filter.IsDropDownOpen = false; await ViewerUi.Settle();
                    }
                }
                var combo = Find<ComboBox>(editor, "EditorLanguageBox"); Assert.Equal(9, combo.Items.Count);
                editor.Height = 480; await ViewerUi.Settle();
                foreach (var buttonName in new[] { "EditorUndoButton", "EditorRedoButton", "EditorBeforeButton", "EditorSaveButton", "EditorDoneButton",
                    "EditorZoomInButton", "EditorZoomOutButton", "EditorFitButton", "EditorActualSizeButton" })
                {
                    var button = Find<Button>(editor, buttonName);
                    var right = button.TranslatePoint(new Avalonia.Point(button.Bounds.Width, button.Bounds.Height), editor)!.Value;
                    Assert.True(right.X <= editor.ClientSize.Width + 0.5 && right.Y < editor.ClientSize.Height,
                        $"{language}: {buttonName} outside the minimum window");
                }
                ViewerUi.SaveFrame(editor, "editor-minimum-" + language);
                editor.Close(); await ViewerUi.Until(() => !editor.IsVisible);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task GeometryAndExistingAiDialogAreLinkedAndClosingCanCancelOrDiscard()
        => ViewerUi.Run(async () =>
        {
            var path = Image(); var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, path); editor = await Open(owner);
                await Select(editor, "Resize");
                Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 32;
                Assert.Equal(24, Find<NumericUpDown>(editor, "EditorResizeHeight").Value);
                await Click(Find<Button>(editor, "EditorApplyResize"));
                await ViewerUi.Until(() => Find<TextBlock>(editor, "EditorDimensions").Text!.StartsWith("32 × 24"));
                await Select(editor, "Rotate"); await Click(Find<Button>(editor, "EditorRotateRight"));
                await ViewerUi.Until(() => Find<TextBlock>(editor, "EditorDimensions").Text!.StartsWith("24 × 32"));
                await Select(editor, "Crop");
                Find<NumericUpDown>(editor, "EditorCropWidth").Value = 12;
                Find<NumericUpDown>(editor, "EditorCropHeight").Value = 12;
                await Click(Find<Button>(editor, "EditorApplyCrop"));
                await ViewerUi.Until(() => Find<TextBlock>(editor, "EditorDimensions").Text!.StartsWith("12 × 12"));
                editor.Close(); await ViewerUi.Until(() => editor.OwnedWindows.Count == 1);
                await Click(Find<Button>(editor.OwnedWindows.Single(), "ChoiceButton2")); Assert.True(editor.IsVisible);
                await CloseDiscard(editor); editor = null;
                Assert.StartsWith("64 × 48", ViewerUi.Control<TextBlock>(owner, "DimensionsInfo").Text);
                typeof(MainWindow).GetField("_vulkanCheck", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner,
                    Task.FromResult(new VulkanStatus(VulkanSupport.Unavailable, VulkanIssue.NoDevice, [])));
                editor = await Open(owner);
                Find<Button>(editor, "EditorToolAiUpscale").BringIntoView(); await ViewerUi.Settle();
                ViewerUi.SaveFrame(editor, "editor-refined-ai-link");
                await Click(Find<Button>(editor, "EditorToolAiUpscale"));
                await ViewerUi.Until(() => editor.OwnedWindows.OfType<AiUpscaleWindow>().Any());
                var ai = editor.OwnedWindows.OfType<AiUpscaleWindow>().Single();
                Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, ai.ActualThemeVariant);
                Assert.Equal(Avalonia.Media.Color.Parse("#363D45"), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(ai.Background).Color);
                ViewerUi.SaveFrame(ai, "editor-ai-graphite");
                editor.OwnedWindows.OfType<AiUpscaleWindow>().Single().Close();
                await ViewerUi.Until(() => editor.OwnedWindows.Count == 0);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });
}
