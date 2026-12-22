using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorDetailUiTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-detail-ui-").FullName;
    public void Dispose() => Directory.Delete(_folder,true);
    private string Source(string fixture="pillow.bmp")
    {
        var path=Path.Combine(_folder,fixture);File.Copy(ViewerUi.Fixture(fixture),path,true);return path;
    }
    private static byte[] Pixel(EditorWindow editor)=>ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor,"EditorImage").Source),5,5);

    [Theory]
    [InlineData("ko")][InlineData("en")][InlineData("es")][InlineData("ja")][InlineData("zh-Hans")]
    [InlineData("zh-Hant")][InlineData("fr")][InlineData("it")][InlineData("ru")]
    public Task DetailToolsPreviewUndoExportAndNarrowLanguageLayout(string language)=>ViewerUi.Run(async()=>
    {
        await LanguageService.ApplyAsync(language);var path=Source();var hash=SHA256.HashData(File.ReadAllBytes(path));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,path);editor=await Open(owner);editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            await Select(editor,"Sharpen");
            Find<NumericUpDown>(editor,"EditorValueAmount").Value=120;
            Find<NumericUpDown>(editor,"EditorValueRadius").Value=2;
            Find<NumericUpDown>(editor,"EditorValueThreshold").Value=.5m;
            await Task.Delay(200);await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-Sharpen-"+language);
            CheckPanel(editor,language);
            await Click(Find<Button>(editor,"EditorApplyButton"));
            await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            await Click(Find<Button>(editor,"EditorUndoButton"));
            await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled && !Find<Button>(editor,"EditorUndoButton").IsEnabled);
            await Select(editor,"BlackWhite");
            await ViewerUi.Until(()=>Pixel(editor)[0]==Pixel(editor)[1] && Pixel(editor)[1]==Pixel(editor)[2]);
            Find<NumericUpDown>(editor,"EditorValueRed").Value=100;
            Find<NumericUpDown>(editor,"EditorValueGreen").Value=0;
            Find<NumericUpDown>(editor,"EditorValueBlue").Value=0;
            await ViewerUi.Until(()=>Pixel(editor) is [255,255,255,255]);
            ViewerUi.SaveFrame(editor,"editor-BlackWhite-"+language);CheckPanel(editor,language);
            await Click(Find<Button>(editor,"EditorApplyButton"));
            await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            await Click(Find<Button>(editor,"EditorUndoButton"));await ViewerUi.Until(()=>Pixel(editor) is [255,0,0,255]);
            await Click(Find<Button>(editor,"EditorRedoButton"));await ViewerUi.Until(()=>Pixel(editor) is [255,255,255,255]);
            var output=Path.Combine(_folder,"bw.png");Assert.True(await editor.SaveEditorToAsync(output));
            await using(var check=await ImageEditorSession.CreateAsync(output,null,TestContext.Current.CancellationToken))
            {
                var encoded=await check.RenderAsync([],TestContext.Current.CancellationToken);
                Assert.Equal([255,255,255,255],encoded.Bgra.Skip((5*encoded.PixelSize.Width+5)*4).Take(4));
            }
            editor.Close();await ViewerUi.Until(()=>owner.Title?.StartsWith("bw.png",StringComparison.Ordinal)==true);
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        return 0;
    });

    private static void CheckPanel(EditorWindow editor,string language)
    {
        var panel=Find<StackPanel>(editor,"EditorToolPanel");
        Assert.Equal(3,panel.GetVisualDescendants().OfType<NumericUpDown>().Count());
        foreach(var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible))
        {Assert.DoesNotContain("editor.",text.Text??"");Assert.True(text.Bounds.Width<=panel.Bounds.Width+.5,language);}
    }

    [Fact]
    public Task ExternalSourceConflictCancelsAndSaveAsUsesTheImmutableSnapshot()=>ViewerUi.Run(async()=>
    {
        var path=Source();var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,path);editor=await Open(owner);await Select(editor,"Brightness");
            Find<NumericUpDown>(editor,"EditorValueBrightness").Value=20;
            await ViewerUi.Until(()=>Pixel(editor) is [255,51,51,255]);
            var changed=File.ReadAllBytes(path);changed[^1]^=1;File.WriteAllBytes(path,changed);
            var save=editor.SaveEditorToAsync(path);await ViewerUi.Until(()=>editor.OwnedWindows.Count==1);
            ViewerUi.SaveFrame(editor.OwnedWindows.Single(),"editor-source-conflict");
            await Click(Find<Button>(editor.OwnedWindows.Single(),"ChoiceButton1"));Assert.False(await save);
            Assert.Equal(changed,File.ReadAllBytes(path));Assert.StartsWith("*",editor.Title!);
            var output=Path.Combine(_folder,"safe.png");Assert.True(await editor.SaveEditorToAsync(output));
            Assert.Equal(changed,File.ReadAllBytes(path));Assert.False(editor.Title!.StartsWith('*'));
            editor.Close();await ViewerUi.Until(()=>owner.Title?.StartsWith("safe.png",StringComparison.Ordinal)==true);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Fact]
    public Task MultiPageRasterNoticePersistsAcrossAllLiveLanguages()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,Source("pillow-3page.tif"),1);editor=await Open(owner);editor.Width=640;editor.Height=480;
            foreach(var language in Picvium.Core.Localization.Languages.Supported)
            {
                await LanguageService.ApplyAsync(language.Code);await ViewerUi.Settle();
                var note=Find<TextBlock>(editor,"EditorRasterNote");Assert.True(note.IsVisible);Assert.DoesNotContain("editor.",note.Text!);
                Assert.True(note.TranslatePoint(new Avalonia.Point(0,note.Bounds.Height),editor)!.Value.Y<=editor.ClientSize.Height+.5);
                ViewerUi.SaveFrame(editor,"editor-raster-notice-"+language.Code);
            }
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Fact]
    public Task AnimationEditorFreezesTheShownFrameAndLeavesTheSourceIntact()=>ViewerUi.Run(async()=>
    {
        var path=Source("pillow-anim.gif");var hash=SHA256.HashData(File.ReadAllBytes(path));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,path);
            await ViewerUi.Until(()=>ViewerUi.Control<Button>(owner,"EditorModeButton").IsEnabled);
            await owner.Actions.ExecuteAsync("view.playPause");
            var shown=ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(owner,"Viewer").Source),5,5);
            editor=await Open(owner);Assert.Equal(shown,Pixel(editor));Assert.True(Find<TextBlock>(editor,"EditorRasterNote").IsVisible);
            ViewerUi.SaveFrame(editor,"editor-selected-animation-frame");
            var target=Path.Combine(_folder,"frame.png");Assert.True(await editor.SaveEditorToAsync(target));
            editor.Close();await ViewerUi.Until(()=>owner.Title?.StartsWith("frame.png",StringComparison.Ordinal)==true);
            Assert.Equal(shown,ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(owner,"Viewer").Source),5,5));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });
}
