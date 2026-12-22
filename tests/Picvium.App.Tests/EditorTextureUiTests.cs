using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorTextureUiTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-texture-ui-").FullName;
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    public void Dispose()
    {
        // The file saved a moment ago can stay open for some milliseconds; one that stays open longer still fails.
        for(var i=0;;i++) try { Directory.Delete(_folder,true); return; } catch(IOException) when(i<20) { Thread.Sleep(50); }
    }
    private async Task<string> Source()
    {
        var source=Path.Combine(_folder,"noisy.png");
        await ImageEncoder.SaveAsync(ViewerUi.Fixture("pillow.bmp"),null,
            [ImageEdit.Resize(new(192,144),ResizeFilter.Nearest),ImageEdit.AdjustColor(new(){Contrast=-60}),ImageEdit.FilmGrain(new(60))],source,ImageEncoder.ForExtension("png")!,0,Token);
        return source;
    }
    private static EditorPreview Frame(EditorWindow editor,string name)=>
        (EditorPreview)typeof(EditorWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(editor)!;
    private static async Task Preview(EditorWindow editor)
    {
        var deadline=DateTime.UtcNow.AddSeconds(20);
        while(typeof(EditorWindow).GetField("_previewRequest",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(editor) is not null)
        {Assert.True(DateTime.UtcNow<deadline,"Texture preview exceeded 20 seconds.");await Task.Delay(20);}
        Assert.NotEqual(L.T("status.editFailed"),Find<TextBlock>(editor,"EditorStatus").Text);
    }
    [Fact]
    public Task CurrentLanguageTextureWorkflow()=>Workflow("ko");

    // This language sweep is selected only at the final implementation checkpoint (user instruction).
    [Theory]
    [InlineData("en")][InlineData("es")][InlineData("ja")][InlineData("zh-Hans")]
    [InlineData("zh-Hant")][InlineData("fr")][InlineData("it")][InlineData("ru")]
    public Task FinalLanguageTextureWorkflow(string language)=>Workflow(language);

    private Task Workflow(string language)=>ViewerUi.Run(async()=>
    {
        await LanguageService.ApplyAsync(language);var source=await Source();var hash=SHA256.HashData(File.ReadAllBytes(source));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            foreach(var tool in new[]{"NoiseReduction","FilmGrain"})
            {
                var initial=Frame(editor,"_basis").Bgra;await Select(editor,tool);
                void Change()
                {
                    if(tool=="NoiseReduction")
                    {Find<NumericUpDown>(editor,"EditorValueNoiseReduction").Value=80;Find<NumericUpDown>(editor,"EditorValueDetail").Value=20;}
                    else
                    {Find<NumericUpDown>(editor,"EditorValueFilmGrain").Value=65;Find<NumericUpDown>(editor,"EditorValueGrainSize").Value=2.5m;Find<NumericUpDown>(editor,"EditorValueGrainSeed").Value=42;}
                }
                Change();await Preview(editor);var draft=Frame(editor,"_draftPreview").Bgra;Assert.NotEqual(initial,draft);
                ViewerUi.SaveFrame(editor,$"editor-{tool}-{language}");
                if(tool=="FilmGrain")
                {Find<NumericUpDown>(editor,"EditorValueGrainSeed").BringIntoView();await ViewerUi.Settle();ViewerUi.SaveFrame(editor,$"editor-{tool}-bottom-{language}");}
                var panel=Find<StackPanel>(editor,"EditorToolPanel");
                foreach(var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible))
                {Assert.DoesNotContain("editor.",text.Text??"");Assert.True(text.Bounds.Width<=panel.Bounds.Width+.5);}
                await Click(Find<Button>(editor,"EditorResetButton"));Assert.Equal(initial,Frame(editor,"_basis").Bgra);
                Change();await Preview(editor);Assert.Equal(draft,Frame(editor,"_draftPreview").Bgra);
                await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
                Assert.Equal(draft,Frame(editor,"_basis").Bgra);
                await Click(Find<Button>(editor,"EditorUndoButton"));await ViewerUi.Until(()=>initial.SequenceEqual(Frame(editor,"_basis").Bgra));
                await Click(Find<Button>(editor,"EditorRedoButton"));await ViewerUi.Until(()=>draft.SequenceEqual(Frame(editor,"_basis").Bgra));
            }
            var expected=Frame(editor,"_basis").Bgra;var output=Path.Combine(_folder,"texture.png");Assert.True(await editor.SaveEditorToAsync(output));
            await using var saved=await ImageEditorSession.CreateAsync(output,null,Token);var exported=(await saved.RenderAsync([],Token)).Bgra;
            Assert.Equal(expected.Length,exported.Length);
            for(var i=0;i<expected.Length;i++)Assert.InRange(Math.Abs(expected[i]-exported[i]),0,1);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));return 0;
    });

    [Theory]
    [InlineData("NoiseReduction")][InlineData("FilmGrain")]
    public Task FullSizeSampleTextureIsBoundedAndReadOnly(string tool)=>ViewerUi.Run(async()=>
    {
        var source=Path.Combine(ViewerUi.RepositoryRoot(),"SAMPLE","SAMPLE_01.jpg");var hash=SHA256.HashData(File.ReadAllBytes(source));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);await Select(editor,tool);
            Find<NumericUpDown>(editor,"EditorValue"+tool).Value=70;
            await Preview(editor);await ViewerUi.Settle();ViewerUi.SaveFrame(editor,$"editor-{tool}-sample");
            var frame=Frame(editor,"_draftPreview");Assert.Equal(4912,frame.ImageSize.Width);
            Assert.True(Math.Max(frame.PixelSize.Width,frame.PixelSize.Height)<=ImageEditorSession.PreviewEdge);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));return 0;
    });

    [Fact]
    public Task RapidTextureDraftCancellationCannotReplaceTheRestoredImage()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,await Source());editor=await Open(owner);var initial=Frame(editor,"_basis").Bgra;await Select(editor,"FilmGrain");
            foreach(var amount in new[]{80,10,100,25})Find<NumericUpDown>(editor,"EditorValueFilmGrain").Value=amount;
            await Click(Find<Button>(editor,"EditorCancelToolButton"));await Task.Delay(200);
            Assert.Equal(initial,Frame(editor,"_basis").Bgra);Assert.False(editor.Title!.StartsWith('*'));
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });
}
