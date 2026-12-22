using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorLocalUiTests : IDisposable
{
    [Fact]
    public Task FinalLiveLanguageChangesPreserveLocalMasksCoordinatesAndSample()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,await Source());editor=await Open(owner);
            editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            foreach(var tool in new[]{"RedEye","SpotRepair"})
            {
                await Select(editor,tool);Coordinate(editor,80,60);
                if(tool=="SpotRepair")
                {Find<NumericUpDown>(editor,"EditorLocalSampleX").Value=220;Find<NumericUpDown>(editor,"EditorLocalSampleY").Value=170;}
                Find<NumericUpDown>(editor,"EditorValueLocalRadius").Value=17;
                await Click(Find<Button>(editor,"EditorLocalAdd"));await Preview(editor);
                var edit=Field<ImageEdit>(editor,"_effectDraft");
                var pixels=Field<EditorPreview>(editor,"_draftPreview").Bgra.ToArray();
                foreach(var language in Picvium.Core.Localization.Languages.Supported)
                {
                    await LanguageService.ApplyAsync(language.Code);await ViewerUi.Settle();
                    Assert.Equal(80,Find<NumericUpDown>(editor,"EditorLocalX").Value);
                    Assert.Equal(60,Find<NumericUpDown>(editor,"EditorLocalY").Value);
                    Assert.Equal(17,Find<NumericUpDown>(editor,"EditorValueLocalRadius").Value);
                    if(tool=="SpotRepair")
                    {Assert.Equal(220,Find<NumericUpDown>(editor,"EditorLocalSampleX").Value);Assert.Equal(170,Find<NumericUpDown>(editor,"EditorLocalSampleY").Value);}
                    Assert.Equal(edit,Field<ImageEdit>(editor,"_effectDraft"));
                    Assert.Equal(pixels,Field<EditorPreview>(editor,"_draftPreview").Bgra);
                }
                await Click(Find<Button>(editor,"EditorCancelToolButton"));
            }
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();await LanguageService.ApplyAsync("ko");}
        return 0;
    });

    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-local-ui-").FullName;
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    public void Dispose()=>Directory.Delete(_folder,true);
    private async Task<string> Source()
    {
        var source=Path.Combine(_folder,"local.png");
        await ImageEncoder.SaveAsync(ViewerUi.Fixture("pillow.bmp"),null,[ImageEdit.Resize(new(320,240),ResizeFilter.Nearest),ImageEdit.AdjustColor(new(){Contrast=-30})],source,ImageEncoder.ForExtension("png")!,0,Token);
        return source;
    }
    private static T Field<T>(EditorWindow editor,string name)=>(T)typeof(EditorWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(editor)!;
    private static async Task Preview(EditorWindow editor)
    {
        var deadline=DateTime.UtcNow.AddSeconds(10);
        while(Field<object?>(editor,"_previewRequest") is not null){Assert.True(DateTime.UtcNow<deadline);await Task.Delay(10);}
        Assert.NotNull(Field<EditorPreview?>(editor,"_draftPreview"));
    }
    private static void Coordinate(EditorWindow editor,int x,int y)
    {Find<NumericUpDown>(editor,"EditorLocalX").Value=x;Find<NumericUpDown>(editor,"EditorLocalY").Value=y;}

    [Fact]
    public Task LocalNumericDraftsResetApplyUndoRedoAndExportPreserveTheSource()=>ViewerUi.Run(async()=>
    {
        var source=await Source();var hash=SHA256.HashData(File.ReadAllBytes(source));var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            var initial=Field<EditorPreview>(editor,"_basis").Bgra;
            await Select(editor,"RedEye");Coordinate(editor,80,60);Find<NumericUpDown>(editor,"EditorValueLocalRadius").Value=20;
            await Click(Find<Button>(editor,"EditorLocalAdd"));await Preview(editor);
            var red=Field<EditorPreview>(editor,"_draftPreview").Bgra;Assert.NotEqual(initial,red);
            ViewerUi.SaveFrame(editor,"editor-RedEye-ko");
            Find<NumericUpDown>(editor,"EditorValueRedThreshold").BringIntoView();await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-RedEye-bottom-ko");
            await Click(Find<Button>(editor,"EditorResetButton"));Assert.False(editor.Title!.StartsWith('*'));
            Coordinate(editor,80,60);Find<NumericUpDown>(editor,"EditorValueLocalRadius").Value=20;
            await Click(Find<Button>(editor,"EditorLocalAdd"));await Preview(editor);Assert.Equal(red,Field<EditorPreview>(editor,"_draftPreview").Bgra);
            await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            Assert.Equal(red,Field<EditorPreview>(editor,"_basis").Bgra);
            await Click(Find<Button>(editor,"EditorUndoButton"));await ViewerUi.Until(()=>initial.SequenceEqual(Field<EditorPreview>(editor,"_basis").Bgra));
            await Click(Find<Button>(editor,"EditorRedoButton"));await ViewerUi.Until(()=>red.SequenceEqual(Field<EditorPreview>(editor,"_basis").Bgra));
            await Select(editor,"SpotRepair");Assert.False(Find<TextBlock>(editor,"EditorLocalCount").Text!.Contains('1'));
            Find<NumericUpDown>(editor,"EditorLocalSampleX").Value=50;Find<NumericUpDown>(editor,"EditorLocalSampleY").Value=50;
            Coordinate(editor,240,170);Find<NumericUpDown>(editor,"EditorValueLocalRadius").Value=16;
            await Click(Find<Button>(editor,"EditorLocalAdd"));await Preview(editor);
            var repaired=Field<EditorPreview>(editor,"_draftPreview").Bgra;Assert.NotEqual(red,repaired);
            ViewerUi.SaveFrame(editor,"editor-SpotRepair-ko");
            Find<NumericUpDown>(editor,"EditorValueLocalFeather").BringIntoView();await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-SpotRepair-bottom-ko");
            var output=Path.Combine(_folder,"repaired.png");Assert.True(await editor.SaveEditorToAsync(output));
            await using var exported=await ImageEditorSession.CreateAsync(output,null,Token);var actual=(await exported.RenderAsync([],Token)).Bgra;
            for(var i=0;i<actual.Length;i++)Assert.InRange(Math.Abs(repaired[i]-actual[i]),0,1);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));return 0;
    });

    [Fact]
    public Task SamplePointerBrushAtZoomUsesRealCoordinatesAndCancelRestoresTheCanvas()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,await Source());editor=await Open(owner);await Select(editor,"SpotRepair");
            await Click(Find<Button>(editor,"EditorZoomInButton"));await Click(Find<Button>(editor,"EditorZoomInButton"));
            var viewport=Find<Border>(editor,"EditorViewport");
            Point At(double x,double y)
            {
                var layout=((double Left,double Top,double Scale))typeof(EditorWindow).GetMethod("EditorImageLayout",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(editor,null)!;
                return new(layout.Left+(x+.5)*layout.Scale,layout.Top+(y+.5)*layout.Scale);
            }
            ViewerUi.Drag(viewport,new Vector(0,0),At(40,40));await ViewerUi.Settle();
            Assert.False(Find<CheckBox>(editor,"EditorLocalSampleMode").IsChecked);
            Assert.Equal(40,Find<NumericUpDown>(editor,"EditorLocalSampleX").Value);Assert.False(editor.Title!.StartsWith('*'));
            var start=At(230,170);var end=At(250,170);ViewerUi.Drag(viewport,end-start,start);await Preview(editor);
            var draft=Field<ImageEdit>(editor,"_effectDraft");Assert.True(draft.Repair!.Dabs.Length>2);
            Assert.Equal(new LocalEditPoint(40,40),draft.Repair.Dabs[0].Source);Assert.Equal(new LocalEditPoint(230,170),draft.Repair.Dabs[0].Target);
            Assert.All(draft.Repair.Dabs,dab=>Assert.Equal(new LocalEditPoint(190,130),new(dab.Target.X-dab.Source.X,dab.Target.Y-dab.Source.Y)));
            var before=Find<Button>(editor,"EditorBeforeButton");before.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Space});Assert.False(Find<Canvas>(editor,"EditorLocalOverlay").IsVisible);
            before.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyUpEvent,Key=Key.Space});Assert.True(Find<Canvas>(editor,"EditorLocalOverlay").IsVisible);
            ViewerUi.SaveFrame(editor,"editor-local-pointer-zoom");
            await Click(Find<Button>(editor,"EditorCancelToolButton"));await Task.Delay(150);
            Assert.False(editor.Title!.StartsWith('*'));Assert.False(Find<Canvas>(editor,"EditorLocalOverlay").IsVisible);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Fact]
    public Task LocalCoordinatesAfterRotationAndOutsideClicksStayWithinTheEditedImage()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,await Source());editor=await Open(owner);await Select(editor,"Rotate");await Click(Find<Button>(editor,"EditorRotateRight"));
            await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);await Select(editor,"RedEye");
            Assert.Equal(239,Find<NumericUpDown>(editor,"EditorLocalX").Maximum);Assert.Equal(319,Find<NumericUpDown>(editor,"EditorLocalY").Maximum);
            var viewport=Find<Border>(editor,"EditorViewport");ViewerUi.Drag(viewport,new Vector(0,0),new Point(1,1));await ViewerUi.Settle();
            Assert.False(editor.Title!.StartsWith("**",StringComparison.Ordinal));Assert.Null(Field<ImageEdit?>(editor,"_effectDraft"));
            Coordinate(editor,10,20);await Click(Find<Button>(editor,"EditorLocalAdd"));await Preview(editor);
            Assert.Equal(new LocalEditPoint(10,20),Assert.Single(Field<ImageEdit>(editor,"_effectDraft").RedEyes!.Centers));
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });
}
