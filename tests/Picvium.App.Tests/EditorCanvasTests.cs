using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ImageMagick;
using Picvium.App.Localization;
using Picvium.Core.Localization;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorCanvasTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-editor-canvas-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Source()
    {
        var path = Path.Combine(_folder, "source.bmp"); File.Copy(ViewerUi.Fixture("pillow.bmp"), path); return path;
    }
    private static async Task Zoom(EditorWindow editor, double percent)
    {
        ViewerUi.Key(editor, Key.D1);
        for (var i = 0; i < 20 && !Find<TextBlock>(editor, "EditorDimensions").Text!.EndsWith($"{percent:0.#}%", StringComparison.Ordinal); i++)
            ViewerUi.Key(editor, Key.OemPlus);
        await ViewerUi.Settle();
        Assert.EndsWith($"{percent:0.#}%", Find<TextBlock>(editor, "EditorDimensions").Text);
    }

    [Fact]
    public Task GraphiteEditorAndDialogsKeepTheViewerLightAndUseTheCiTokens()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner);
                Assert.Equal(ThemeVariant.Light, owner.ActualThemeVariant); Assert.Equal(ThemeVariant.Dark, editor.ActualThemeVariant);
                Assert.Equal(Color.Parse("#F4F6F9"), Assert.IsAssignableFrom<ISolidColorBrush>(owner.Background).Color);
                Assert.Equal(Color.Parse("#1D2126"), Assert.IsAssignableFrom<ISolidColorBrush>(editor.Background).Color);
                Assert.Equal(Color.Parse("#272C32"), Assert.IsAssignableFrom<ISolidColorBrush>(Find<Border>(editor, "EditorSidebar").Background).Color);
                Assert.Equal(Color.Parse("#F0F2F5"), Assert.IsAssignableFrom<ISolidColorBrush>(editor.Foreground).Color);
                Assert.Equal(Color.Parse("#383B40"), Assert.IsAssignableFrom<ISolidColorBrush>(Find<Border>(editor, "EditorViewport").Background).Color);
                Assert.Equal(Color.Parse("#252A30"), Assert.IsAssignableFrom<ISolidColorBrush>(Find<Border>(editor, "EditorToolbar").Background).Color);
                await Select(editor, "Brightness"); Find<NumericUpDown>(editor, "EditorValueBrightness").Value = 20;
                Assert.Equal(Color.Parse("#20252A"), Assert.IsAssignableFrom<ISolidColorBrush>(Find<NumericUpDown>(editor, "EditorValueBrightness").Background).Color);
                Assert.Equal(Color.Parse("#25414C"), Assert.IsAssignableFrom<ISolidColorBrush>(Find<Border>(editor, "EditorSelectedTool").Background).Color);
                await ViewerUi.Settle(); ViewerUi.SaveFrame(editor, "editor-refined-brightness");
                ViewerUi.SaveDpiFrames(editor, "editor-refined-brightness");
                editor.Close(); await ViewerUi.Until(() => editor.OwnedWindows.Count == 1);
                var dialog = editor.OwnedWindows.Single(); await ViewerUi.Settle();
                Assert.Equal(ThemeVariant.Dark, dialog.ActualThemeVariant);
                Assert.Equal(Color.Parse("#363D45"), Assert.IsAssignableFrom<ISolidColorBrush>(dialog.Background).Color);
                ViewerUi.SaveFrame(dialog, "editor-graphite-confirm");
                await Click(Find<Button>(dialog, "ChoiceButton2"));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task ZoomAtPointerAndPanClampWithoutChangingTheEdits()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner);
                editor.Width = 640; editor.Height = 480; await ViewerUi.Settle();
                var viewport = Find<Border>(editor, "EditorViewport"); var image = Find<Image>(editor, "EditorImage");
                await Zoom(editor, 1600);
                Assert.Equal(64 * 16 / editor.RenderScaling, image.Width, 3);
                var pan = Assert.IsType<TranslateTransform>(Find<Border>(editor, "EditorImageSurface").RenderTransform);
                ViewerUi.Wheel(viewport, 1, position: new Point(viewport.Bounds.Width / 2 + 40, viewport.Bounds.Height / 2));
                await ViewerUi.Settle();
                ViewerUi.SaveFrame(editor, "editor-graphite-zoom-anchor");
                Assert.True(Math.Abs(pan.X + 20) < 0.001,
                    $"anchor pan={pan.X}, image={image.Width}, viewport={viewport.Bounds.Width}, scaling={editor.RenderScaling}, zoom={Find<TextBlock>(editor, "EditorDimensions").Text}");
                ViewerUi.Drag(viewport, new(10000, 10000));
                Assert.Equal((image.Width - viewport.Bounds.Width) / 2, pan.X, 3);
                Assert.Equal((image.Height - viewport.Bounds.Height) / 2, pan.Y, 3);
                Assert.False(Find<Button>(editor, "EditorUndoButton").IsEnabled); Assert.False(editor.Title!.StartsWith('*'));
                ViewerUi.SaveFrame(editor, "editor-graphite-zoom-pan");
                await Click(Find<Button>(editor, "EditorFitButton")); Assert.Equal(0, pan.X); Assert.Equal(0, pan.Y);
                Assert.Equal(64 / editor.RenderScaling, image.Width, 3);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task CropAfterZoomUsesOriginalPixelCoordinates()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, Source()); editor = await Open(owner); editor.Width = 640; editor.Height = 640;
                await Select(editor, "Crop");
                Find<NumericUpDown>(editor, "EditorCropWidth").Value = 16; Find<NumericUpDown>(editor, "EditorCropHeight").Value = 16;
                Find<NumericUpDown>(editor, "EditorCropX").Value = 24; Find<NumericUpDown>(editor, "EditorCropY").Value = 16;
                await Zoom(editor, 1600);
                var image = Find<Image>(editor, "EditorImage"); var viewport = Find<Border>(editor, "EditorViewport");
                ViewerUi.Drag(viewport, new(5 * image.Width / 64, 0));
                Assert.Equal(29, Find<NumericUpDown>(editor, "EditorCropX").Value); Assert.Equal(16, Find<NumericUpDown>(editor, "EditorCropWidth").Value);
                ViewerUi.SaveFrame(editor, "editor-graphite-zoom-crop");
                await Click(Find<Button>(editor, "EditorApplyCrop"));
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
                Assert.StartsWith("16 × 16", Find<TextBlock>(editor, "EditorDimensions").Text);
                await Click(Find<Button>(editor, "EditorUndoButton"));
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
                Assert.StartsWith("64 × 48", Find<TextBlock>(editor, "EditorDimensions").Text);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });

    [Fact]
    public Task PercentResizeKeepsFractionalInputLanguageAndFilterAndReallyExports()
        => ViewerUi.Run(async () =>
        {
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                var source = Source(); var hash = SHA256.HashData(File.ReadAllBytes(source));
                await ViewerUi.Open(owner, source); editor = await Open(owner); await Select(editor, "Resize");
                Find<ComboBox>(editor, "EditorResizeUnits").SelectedIndex = 1;
                Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 100.1m;
                Assert.Equal(100.1m, Find<NumericUpDown>(editor, "EditorResizeHeight").Value);
                Find<NumericUpDown>(editor, "EditorResizeWidth").Value = 50;
                Find<ComboBox>(editor, "EditorResizeFilter").SelectedIndex = 1;
                foreach (var language in Languages.Supported)
                {
                    Find<ComboBox>(editor, "EditorLanguageBox").SelectedItem = language;
                    await ViewerUi.Until(() => LanguageService.Current == language.Code);
                    await ViewerUi.Settle();
                    Assert.Equal(1, Find<ComboBox>(editor, "EditorResizeUnits").SelectedIndex);
                    Assert.Equal(1, Find<ComboBox>(editor, "EditorResizeFilter").SelectedIndex);
                    Assert.Equal(50, Find<NumericUpDown>(editor, "EditorResizeWidth").Value);
                    Assert.Contains(Find<ComboBox>(editor, "EditorResizeFilter").GetVisualDescendants().OfType<TextBlock>(),
                        text => text.Text == L.T("editor.filterNearest"));
                    var popup = Find<ComboBox>(editor, "EditorResizeFilter"); popup.IsDropDownOpen = true;
                    await ViewerUi.Settle(); ViewerUi.SaveComboPopup(popup, "editor-filter-" + language.Code);
                    popup.IsDropDownOpen = false; await ViewerUi.Settle();
                }
                Find<ComboBox>(editor, "EditorResizeUnits").SelectedIndex = 0;
                Assert.Equal(32, Find<NumericUpDown>(editor, "EditorResizeWidth").Value);
                Assert.Equal(24, Find<NumericUpDown>(editor, "EditorResizeHeight").Value);
                ViewerUi.SaveFrame(editor, "editor-graphite-resize-filter");
                var filter = Find<ComboBox>(editor, "EditorResizeFilter"); filter.IsDropDownOpen = true;
                await ViewerUi.Settle(); ViewerUi.SaveComboPopup(filter, "editor-refined-filter-live");
                filter.IsDropDownOpen = false; await ViewerUi.Settle();
                await Click(Find<Button>(editor, "EditorApplyResize"));
                await ViewerUi.Until(() => Find<Button>(editor, "EditorSaveButton").IsEnabled);
                var output = Path.Combine(_folder, "resized.png"); Assert.True(await editor.SaveEditorToAsync(output));
                using var decoded = ImageDecoder.Decode(output, TestContext.Current.CancellationToken);
                Assert.Equal(32, decoded.Size.Width); Assert.Equal(24, decoded.Size.Height);
                Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(source)));
                editor.Close(); await ViewerUi.Until(() => owner.Title?.StartsWith("resized.png", StringComparison.Ordinal) == true);
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); await LanguageService.ApplyAsync("ko"); }
            return 0;
        });

    [Fact]
    public Task TransparentPixelsShowANeutralCheckerboardInsideTheImageOnly()
        => ViewerUi.Run(async () =>
        {
            var source = Path.Combine(_folder, "transparent.png"); var rgba = new byte[128 * 128 * 4];
            for (var y = 0; y < 128; y++) for (var x = 0; x < 64; x++) { var i = (y * 128 + x) * 4; rgba[i] = rgba[i + 3] = 255; }
            using (var input = new MagickImage(rgba, new PixelReadSettings(128,128,StorageType.Char,PixelMapping.RGBA))) input.Write(source, MagickFormat.Png);
            var owner = ViewerUi.Show(); EditorWindow? editor = null;
            try
            {
                await ViewerUi.Open(owner, source); editor = await Open(owner); await ViewerUi.Settle();
                ViewerUi.SaveFrame(editor, "editor-graphite-transparency");
                using var frame = ViewerUi.Capture(editor);
                var surface = Find<Border>(editor, "EditorImageSurface");
                byte[] At(double y)
                {
                    var at = surface.TranslatePoint(new Point(surface.Width - 4,y),editor)!.Value;
                    return ViewerUi.Pixel(frame,(int)(at.X * editor.RenderScaling),(int)(at.Y * editor.RenderScaling));
                }
                var a = At(4); var b = At(12);
                Assert.NotEqual(a,b); Assert.Contains(a[0],new byte[] {27,41}); Assert.Contains(b[0],new byte[] {27,41});
                Assert.Equal(a[0],a[1]); Assert.Equal(a[1],a[2]); Assert.Equal(b[0],b[1]); Assert.Equal(b[1],b[2]);
                Assert.False(editor.Title!.StartsWith('*'));
            }
            finally { if (editor is not null) await CloseDiscard(editor); owner.Close(); }
            return 0;
        });
}
