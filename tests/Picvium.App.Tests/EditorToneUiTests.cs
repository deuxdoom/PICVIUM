using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorToneUiTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-tone-ui-").FullName;
    public void Dispose()=>Directory.Delete(_folder,true);
    private static byte[] Pixel(EditorWindow editor)=>ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor,"EditorImage").Source),5,5);
    [Theory]
    [InlineData("ko")][InlineData("en")][InlineData("es")][InlineData("ja")][InlineData("zh-Hans")]
    [InlineData("zh-Hant")][InlineData("fr")][InlineData("it")][InlineData("ru")]
    public Task LevelsHistogramVibranceInputsHistoryAndExportInEveryLanguage(string language)=>ViewerUi.Run(async()=>
    {
        await LanguageService.ApplyAsync(language);
        var source=Path.Combine(_folder,"source.png");
        await ImageEncoder.SaveAsync(ViewerUi.Fixture("pillow.bmp"),null,[ImageEdit.AdjustColor(new(){Contrast=-50})],source,ImageEncoder.ForExtension("png")!,0,TestContext.Current.CancellationToken);
        var hash=SHA256.HashData(File.ReadAllBytes(source));var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            var initial=Pixel(editor);await Select(editor,"Levels");
            var plot=Find<EditorHistogramPlot>(editor,"EditorHistogram");await ViewerUi.Until(()=>plot.Histogram is not null);
            Assert.Equal(64*48,plot.Histogram!.SampleCount);Assert.Equal(64*48,plot.Histogram.Red.Sum());
            Find<NumericUpDown>(editor,"EditorValueBlack").Value=190;
            Find<NumericUpDown>(editor,"EditorValueWhite").Value=100;
            Assert.True(Find<NumericUpDown>(editor,"EditorValueWhite").Value>Find<NumericUpDown>(editor,"EditorValueBlack").Value);
            Find<NumericUpDown>(editor,"EditorValueBlack").Value=40;
            Find<NumericUpDown>(editor,"EditorValueWhite").Value=200;
            Find<NumericUpDown>(editor,"EditorValueMidGamma").Value=1.2m;
            await ViewerUi.Until(()=>!initial.SequenceEqual(Pixel(editor)));await ViewerUi.Settle();
            ViewerUi.SaveFrame(editor,"editor-Levels-"+language);CheckPanel(editor);
            await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            var levels=Pixel(editor);await Click(Find<Button>(editor,"EditorUndoButton"));await ViewerUi.Until(()=>initial.SequenceEqual(Pixel(editor)));
            await Click(Find<Button>(editor,"EditorRedoButton"));await ViewerUi.Until(()=>levels.SequenceEqual(Pixel(editor)));
            await Select(editor,"Vibrance");Find<NumericUpDown>(editor,"EditorValueVibrance").Value=80;
            await ViewerUi.Until(()=>!levels.SequenceEqual(Pixel(editor)));ViewerUi.SaveFrame(editor,"editor-Vibrance-"+language);CheckPanel(editor);
            await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            var vibrant=Pixel(editor);
            var output=Path.Combine(_folder,"tone.png");Assert.True(await editor.SaveEditorToAsync(output));
            editor.Close();await ViewerUi.Until(()=>owner.Title?.StartsWith("tone.png",StringComparison.Ordinal)==true);
            var exported=ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(owner,"Viewer").Source),5,5);
            // Q16 processing rounds once when an 8-bit PNG is encoded.
            for(var c=0;c<3;c++)Assert.InRange(Math.Abs(vibrant[c]-exported[c]),0,1);
            Assert.Equal(vibrant[3],exported[3]);
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });
    private static void CheckPanel(EditorWindow editor)
    {
        var panel=Find<StackPanel>(editor,"EditorToolPanel");
        foreach(var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible))
        {Assert.DoesNotContain("editor.",text.Text??"");Assert.True(text.Bounds.Width<=panel.Bounds.Width+.5);}
    }

    [Fact]
    public Task SampleHistogramUsesTheBoundedProxyAndLeavesThePhotoReadOnly()=>ViewerUi.Run(async()=>
    {
        var source=Path.Combine(ViewerUi.RepositoryRoot(),"SAMPLE","SAMPLE_01.jpg");var hash=SHA256.HashData(File.ReadAllBytes(source));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);await Select(editor,"Levels");
            var plot=Find<EditorHistogramPlot>(editor,"EditorHistogram");await ViewerUi.Until(()=>plot.Histogram is not null);
            Assert.InRange(plot.Histogram!.SampleCount,1,ImageEditorSession.PreviewEdge*ImageEditorSession.PreviewEdge);
            Assert.True(plot.Histogram.Red.Count(n=>n>0)>200);
            Find<NumericUpDown>(editor,"EditorValueMidGamma").Value=1.1m;await Task.Delay(200);await ViewerUi.Settle();
            ViewerUi.SaveFrame(editor,"editor-Levels-sample");
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));return 0;
    });
}
