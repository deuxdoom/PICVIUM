using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorCurveUiTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-curve-ui-").FullName;
    public void Dispose()=>Directory.Delete(_folder,true);
    private static byte[] Pixel(EditorWindow editor,int x=5,int y=5)=>ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor,"EditorImage").Source),x,y);
    private async Task<string> Source()
    {
        var path=Path.Combine(_folder,"source.png");
        await ImageEncoder.SaveAsync(ViewerUi.Fixture("pillow.bmp"),null,[ImageEdit.AdjustColor(new(){Contrast=-50})],path,
            ImageEncoder.ForExtension("png")!,0,TestContext.Current.CancellationToken);return path;
    }

    [Theory]
    [InlineData("ko")][InlineData("en")][InlineData("es")][InlineData("ja")][InlineData("zh-Hans")]
    [InlineData("zh-Hant")][InlineData("fr")][InlineData("it")][InlineData("ru")]
    public Task CurvePointControlsBlurHistoryAndExportInEveryLanguage(string language)=>ViewerUi.Run(async()=>
    {
        await LanguageService.ApplyAsync(language);var path=await Source();var hash=SHA256.HashData(File.ReadAllBytes(path));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,path);editor=await Open(owner);editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            var initial=Pixel(editor);await Select(editor,"ToneCurve");
            await Click(Find<Button>(editor,"EditorCurveAdd"));
            var plot=Find<EditorCurvePlot>(editor,"EditorCurve");Assert.Equal(3,plot.Curve.Points.Length);Assert.True(plot.CanRemove);
            Find<NumericUpDown>(editor,"EditorCurveX").Value=1;Assert.True(Find<NumericUpDown>(editor,"EditorCurveX").Value<1);
            Find<NumericUpDown>(editor,"EditorCurveX").Value=.5m;Find<NumericUpDown>(editor,"EditorCurveY").Value=.2m;
            await ViewerUi.Until(()=>!initial.SequenceEqual(Pixel(editor)));
            await Click(Find<Button>(editor,"EditorCurveAdd"));Assert.Equal(4,plot.Curve.Points.Length);
            await Click(Find<Button>(editor,"EditorCurveRemove"));Assert.Equal(3,plot.Curve.Points.Length);
            plot.BringIntoView();await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-ToneCurve-"+language);CheckPanel(editor);
            await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            var curved=Pixel(editor);await Click(Find<Button>(editor,"EditorUndoButton"));await ViewerUi.Until(()=>initial.SequenceEqual(Pixel(editor)));
            await Click(Find<Button>(editor,"EditorRedoButton"));await ViewerUi.Until(()=>curved.SequenceEqual(Pixel(editor)));
            await Select(editor,"Blur");var edge=Pixel(editor,31,23);Find<NumericUpDown>(editor,"EditorValueBlurRadius").Value=2;
            await ViewerUi.Until(()=>!edge.SequenceEqual(Pixel(editor,31,23)));ViewerUi.SaveFrame(editor,"editor-Blur-"+language);CheckPanel(editor);
            await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            var blurred=Pixel(editor,31,23);var output=Path.Combine(_folder,"curve-blur.png");Assert.True(await editor.SaveEditorToAsync(output));
            editor.Close();await ViewerUi.Until(()=>owner.Title?.StartsWith("curve-blur.png",StringComparison.Ordinal)==true);
            var exported=ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(owner,"Viewer").Source),31,23);
            for(var c=0;c<3;c++)Assert.InRange(Math.Abs(blurred[c]-exported[c]),0,1);Assert.Equal(blurred[3],exported[3]);
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Fact]
    public Task CurvePointerDragKeyboardDeleteAndLiveLanguageKeepCoordinatesValid()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,await Source());editor=await Open(owner);await Select(editor,"ToneCurve");
            var plot=Find<EditorCurvePlot>(editor,"EditorCurve");await Click(plot);Assert.Equal(3,plot.Curve.Points.Length);
            ViewerUi.Drag(plot,new Vector(0,-30));await ViewerUi.Settle();Assert.True(plot.Curve.Points[1].Y>.5);
            var y=plot.Selected.Y;plot.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Up});Assert.True(plot.Selected.Y>y);
            foreach(var language in Picvium.Core.Localization.Languages.Supported)
            {
                await LanguageService.ApplyAsync(language.Code);await ViewerUi.Settle();
                Assert.Equal(3,plot.Curve.Points.Length);Assert.Equal((decimal)plot.Selected.Y,Find<NumericUpDown>(editor,"EditorCurveY").Value);
            }
            ViewerUi.SaveFrame(editor,"editor-curve-pointer");
            plot.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Delete});Assert.Equal(2,plot.Curve.Points.Length);Assert.True(plot.Curve.IsNeutral);
            Assert.False(Find<Button>(editor,"EditorCurveRemove").IsEnabled);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Fact]
    public Task SampleCurveAndBlurPreviewLeavesTheOriginalPhotoIntact()=>ViewerUi.Run(async()=>
    {
        var path=Path.Combine(ViewerUi.RepositoryRoot(),"SAMPLE","SAMPLE_01.jpg");var hash=SHA256.HashData(File.ReadAllBytes(path));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,path);editor=await Open(owner);await Select(editor,"ToneCurve");
            await Click(Find<Button>(editor,"EditorCurveAdd"));Find<NumericUpDown>(editor,"EditorCurveY").Value=.6m;
            var plot=Find<EditorCurvePlot>(editor,"EditorCurve");plot.BringIntoView();await Task.Delay(250);await ViewerUi.Settle();
            ViewerUi.SaveFrame(editor,"editor-ToneCurve-sample");
            await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            await Select(editor,"Blur");Find<NumericUpDown>(editor,"EditorValueBlurRadius").Value=10;
            await Task.Delay(250);await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-Blur-sample");
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));return 0;
    });
    private static void CheckPanel(EditorWindow editor)
    {
        var panel=Find<StackPanel>(editor,"EditorToolPanel");
        foreach(var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible))
        {Assert.DoesNotContain("editor.",text.Text??"");Assert.True(text.Bounds.Width<=panel.Bounds.Width+.5);}
    }
}
