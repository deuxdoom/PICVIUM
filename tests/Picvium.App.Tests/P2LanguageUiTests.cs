using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

// Run together once, at the end of the overall P2 implementation. No per-ticket language runs.
public sealed class P2LanguageUiTests
{
    [Theory]
    [InlineData("ko")][InlineData("en")][InlineData("es")][InlineData("ja")][InlineData("zh-Hans")]
    [InlineData("zh-Hant")][InlineData("fr")][InlineData("it")][InlineData("ru")]
    public Task AllP2PanelsAndNewToolsFitNarrowWindows(string language)=>ViewerUi.Run(async()=>
    {
        await LanguageService.ApplyAsync(language); var owner=ViewerUi.Show(); EditorWindow? editor=null;
        try
        {
            var advanced=new BatchOptionsWindow(new()) { Width=440,Height=500 };
            advanced.Show(owner); await Inspect(advanced,"p2-batch-advanced-"+language); advanced.Close();
            var edit=new MetadataEditWindow(null) { Width=380,Height=400 }; edit.Show(owner); await Inspect(edit,"p2-metadata-edit-"+language); edit.Close();
            var tags=new MetadataTagsWindow([new("EXIF","Artist","Picvium"),new("XMP","Rating","4")]) { Width=420,Height=360 };
            tags.Show(owner); await Inspect(tags,"p2-metadata-tags-"+language); tags.Close();
            var compare=new CompareWindow([ViewerUi.Fixture("pillow.bmp"),ViewerUi.Fixture("orient-6.jpg")]) { Width=640,Height=440 };
            compare.Show(owner); await ViewerUi.Until(()=>compare.LoadedCount==2); await Inspect(compare,"p2-compare-"+language); compare.Close();
            var histogram=new HistogramWindow(ViewerUi.Fixture("pillow.bmp"),0) { Width=380,Height=320 }; histogram.Show(owner);
            await ViewerUi.Until(()=>histogram.Histogram is not null); await Inspect(histogram,"p2-histogram-"+language); histogram.Close();
            var settingsTask=SettingsWindow.ShowAsync(owner,new Picvium.Core.Settings.PicviumSettings(),true,"settings.ini");
            await ViewerUi.Until(()=>owner.OwnedWindows.OfType<SettingsWindow>().Any()); var settings=owner.OwnedWindows.OfType<SettingsWindow>().Single();
            settings.Width=440; settings.Height=480; await Inspect(settings,"p2-export-settings-"+language); settings.Close(null); await settingsTask;
            await ViewerUi.Open(owner,ViewerUi.Fixture("pillow.bmp")); editor=await Open(owner); editor.Width=640; editor.Height=640; await ViewerUi.Settle();
            foreach(var tool in new[]{"Annotation","Watermark","Canvas","Border","Eyedropper","Presets"})
            {
                // Functional pointer selection is covered separately; this sweep inspects every localized panel.
                var select=typeof(EditorWindow).GetMethod("SelectEditorToolAsync",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                await (Task)select.Invoke(editor,[Enum.Parse<EditorTool>(tool)])!;
                await ViewerUi.Until(()=>Find<StackPanel>(editor,"EditorToolPanel").IsVisible);
                await Inspect(editor,$"p2-editor-{tool}-{language}");
                if(tool!="Eyedropper") await Click(Find<Button>(editor,"EditorResetButton"));
            }
        }
        finally { if(editor is not null) await CloseDiscard(editor); foreach(var window in owner.OwnedWindows.ToArray()) window.Close(); owner.Close(); }
        return 0;
    });
    private static async Task Inspect(Window window,string capture)
    {
        await ViewerUi.Settle();
        foreach(var scroll in window.GetVisualDescendants().OfType<ScrollViewer>().Where(s=>s.Extent.Height>s.Viewport.Height+1).ToArray())
        {
            scroll.Offset=default; await ViewerUi.Settle(); ViewerUi.SaveFrame(window,capture+"-top");
            scroll.Offset=new Vector(0,Math.Max(0,scroll.Extent.Height-scroll.Viewport.Height)); await ViewerUi.Settle(); ViewerUi.SaveFrame(window,capture+"-bottom");
        }
        foreach(var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible && t.Bounds.Width>0 && t.TextWrapping==TextWrapping.Wrap))
        {
            if(text.Parent is Button || text.Name=="EditorBackLabel") continue;
            Assert.True(double.IsFinite(text.Bounds.Height),$"{capture}: invalid text height");
            Assert.True(text.TextLayout.Height<=text.Bounds.Height+1,$"{capture}: '{text.Text}' needs {text.TextLayout.Height}, has {text.Bounds.Height}");
            Assert.False(text.Text?.StartsWith("editor.",StringComparison.Ordinal)==true || text.Text?.StartsWith("batch.",StringComparison.Ordinal)==true,$"{capture}: missing translation {text.Text}");
        }
        ViewerUi.SaveFrame(window,capture);
    }
}
