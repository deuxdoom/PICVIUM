using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorSpatialUiTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-spatial-ui-").FullName;
    public void Dispose()=>Directory.Delete(_folder,true);
    private string Source()
    {var path=Path.Combine(_folder,"source.bmp");File.Copy(ViewerUi.Fixture("pillow.bmp"),path,true);return path;}
    private static byte[] Pixel(EditorWindow editor,int x=5,int y=5)=>ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor,"EditorImage").Source),x,y);
    private static Task Dimensions(EditorWindow editor,int width,int height)=>ViewerUi.Until(()=>
        Find<Button>(editor,"EditorSaveButton").IsEnabled && Find<TextBlock>(editor,"EditorDimensions").Text!.StartsWith($"{width} × {height} px",StringComparison.Ordinal));

    [Theory]
    [InlineData("ko")][InlineData("en")][InlineData("es")][InlineData("ja")][InlineData("zh-Hans")]
    [InlineData("zh-Hant")][InlineData("fr")][InlineData("it")][InlineData("ru")]
    public Task VignetteStraightenDraftDimensionsResetHistoryCropAndExportInEveryLanguage(string language)=>ViewerUi.Run(async()=>
    {
        await LanguageService.ApplyAsync(language);var source=Source();var hash=SHA256.HashData(File.ReadAllBytes(source));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            var initial=Pixel(editor);await Select(editor,"Vignette");
            Find<NumericUpDown>(editor,"EditorValueVignetteAmount").Value=60;
            Find<NumericUpDown>(editor,"EditorValueCenterX").Value=45;
            Find<NumericUpDown>(editor,"EditorValueCenterY").Value=55;
            Find<NumericUpDown>(editor,"EditorValueVignetteRadius").Value=1.2m;
            Find<NumericUpDown>(editor,"EditorValueFeather").Value=70;
            await ViewerUi.Until(()=>Pixel(editor)[0]<initial[0]);ViewerUi.SaveFrame(editor,"editor-Vignette-"+language);CheckPanel(editor);
            Find<NumericUpDown>(editor,"EditorValueFeather").BringIntoView();await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-Vignette-bottom-"+language);
            await Click(Find<Button>(editor,"EditorApplyButton"));await Dimensions(editor,64,48);
            var vignette=Pixel(editor);await Click(Find<Button>(editor,"EditorUndoButton"));await ViewerUi.Until(()=>initial.SequenceEqual(Pixel(editor)));
            await Click(Find<Button>(editor,"EditorRedoButton"));await ViewerUi.Until(()=>vignette.SequenceEqual(Pixel(editor)));
            await Select(editor,"Straighten");Find<NumericUpDown>(editor,"EditorValueAngle").Value=30;
            Find<CheckBox>(editor,"EditorStraightenAutoCrop").IsChecked=false;
            await Dimensions(editor,80,74);Assert.Equal(0,Pixel(editor,0,0)[3]);Assert.Equal(8,Find<Canvas>(editor,"EditorStraightenOverlay").Children.Count);
            ViewerUi.SaveFrame(editor,"editor-Straighten-"+language);CheckPanel(editor);
            await Click(Find<Button>(editor,"EditorResetButton"));await Dimensions(editor,64,48);Assert.Equal(vignette,Pixel(editor));
            Find<NumericUpDown>(editor,"EditorValueAngle").Value=30;await Dimensions(editor,48,27);
            ViewerUi.SaveFrame(editor,"editor-Straighten-crop-"+language);
            await Click(Find<Button>(editor,"EditorApplyButton"));await Dimensions(editor,48,27);
            await Click(Find<Button>(editor,"EditorUndoButton"));await Dimensions(editor,64,48);
            await Click(Find<Button>(editor,"EditorRedoButton"));await Dimensions(editor,48,27);
            await Select(editor,"Crop");Find<ComboBox>(editor,"EditorCropRatio").SelectedIndex=0;
            Find<NumericUpDown>(editor,"EditorCropWidth").Value=20;Find<NumericUpDown>(editor,"EditorCropHeight").Value=10;
            var output=Path.Combine(_folder,"spatial.png");Assert.True(await editor.SaveEditorToAsync(output));
            using(var decoded=ImageDecoder.Decode(output,TestContext.Current.CancellationToken))Assert.Equal(new Picvium.Core.Imaging.ImagePixelSize(20,10),decoded.Size);
            editor.Close();await ViewerUi.Until(()=>owner.Title?.StartsWith("spatial.png",StringComparison.Ordinal)==true);
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Fact]
    public Task GeometricDraftSurvivesLiveLanguagesAndBeforeAfterAndCancelRestoresTheCanvas()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,Source());editor=await Open(owner);await Select(editor,"Straighten");
            Find<NumericUpDown>(editor,"EditorValueAngle").Value=30;Find<CheckBox>(editor,"EditorStraightenAutoCrop").IsChecked=false;await Dimensions(editor,80,74);
            var before=Find<Button>(editor,"EditorBeforeButton");
            before.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Space});await Dimensions(editor,64,48);
            Assert.False(Find<Canvas>(editor,"EditorStraightenOverlay").IsVisible);
            before.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyUpEvent,Key=Key.Space});await Dimensions(editor,80,74);
            foreach(var language in Picvium.Core.Localization.Languages.Supported)
            {
                await LanguageService.ApplyAsync(language.Code);await ViewerUi.Settle();
                Assert.Equal(30,Find<NumericUpDown>(editor,"EditorValueAngle").Value);Assert.False(Find<CheckBox>(editor,"EditorStraightenAutoCrop").IsChecked);
                Assert.StartsWith("80 × 74 px",Find<TextBlock>(editor,"EditorDimensions").Text!);
            }
            ViewerUi.SaveFrame(editor,"editor-straighten-live-draft");
            await Click(Find<Button>(editor,"EditorCancelToolButton"));await Dimensions(editor,64,48);
            Assert.False(editor.Title!.StartsWith('*'));Assert.False(Find<Canvas>(editor,"EditorStraightenOverlay").IsVisible);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Fact]
    public Task SampleVignetteAndStraightenPreviewKeepThePhotoReadOnly()=>ViewerUi.Run(async()=>
    {
        var path=Path.Combine(ViewerUi.RepositoryRoot(),"SAMPLE","SAMPLE_01.jpg");var hash=SHA256.HashData(File.ReadAllBytes(path));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,path);editor=await Open(owner);await Select(editor,"Vignette");
            Find<NumericUpDown>(editor,"EditorValueVignetteAmount").Value=60;await Task.Delay(250);await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-Vignette-sample");
            await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            await Select(editor,"Straighten");Find<NumericUpDown>(editor,"EditorValueAngle").Value=8;
            await Task.Delay(300);await ViewerUi.Settle();ViewerUi.SaveFrame(editor,"editor-Straighten-sample");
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
