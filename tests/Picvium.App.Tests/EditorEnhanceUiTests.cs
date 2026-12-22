using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorEnhanceUiTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-enhance-ui-").FullName;
    public void Dispose()=>Directory.Delete(_folder,true);
    private async Task<string> Source()
    {
        var source=Path.Combine(_folder,"source.png");
        await ImageEncoder.SaveAsync(ViewerUi.Fixture("pillow.bmp"),null,[ImageEdit.AdjustColor(new(){Contrast=-60})],source,ImageEncoder.ForExtension("png")!,0,TestContext.Current.CancellationToken);
        return source;
    }
    private static byte[] Pixel(EditorWindow editor)=>ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor,"EditorImage").Source),20,12);
    private static async Task Preview(EditorWindow editor)
    {
        var deadline=DateTime.UtcNow.AddSeconds(20);
        while(typeof(EditorWindow).GetField("_previewRequest",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(editor) is not null)
        {Assert.True(DateTime.UtcNow<deadline,"Full input preview did not complete in 20 seconds.");await Task.Delay(20);}
        Assert.NotEqual(L.T("status.editFailed"),Find<TextBlock>(editor,"EditorStatus").Text);
    }
    private static void CheckPanel(EditorWindow editor)
    {
        var panel=Find<StackPanel>(editor,"EditorToolPanel");
        foreach(var text in panel.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible))
        {
            Assert.DoesNotContain("editor.",text.Text??"");Assert.True(text.Bounds.Width<=panel.Bounds.Width+.5);
            if(text.TextWrapping==Avalonia.Media.TextWrapping.NoWrap && text.FindAncestorOfType<TextBox>() is null)
                Assert.True(text.DesiredSize.Width-text.Margin.Left-text.Margin.Right<=text.Bounds.Width+.5,$"Clipped: {text.Text}");
        }
    }

    [Fact]
    public Task CurrentLanguageWorkflow()=>RunWorkflow("ko");

    [Theory]
    [InlineData("en")][InlineData("es")][InlineData("ja")][InlineData("zh-Hans")]
    [InlineData("zh-Hant")][InlineData("fr")][InlineData("it")][InlineData("ru")]
    public Task AllThreeToolsPreviewResetHistoryAndExportInEveryLanguage(string language)=>RunWorkflow(language);

    private Task RunWorkflow(string language)=>ViewerUi.Run(async()=>
    {
        await LanguageService.ApplyAsync(language);var source=await Source();var hash=SHA256.HashData(File.ReadAllBytes(source));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);editor.Width=640;editor.Height=640;await ViewerUi.Settle();
            foreach(var tool in new[]{"ShadowsHighlights","Clarity","AutoEnhance"})
            {
                var initial=Pixel(editor);await Select(editor,tool);
                if(tool=="ShadowsHighlights")
                {Find<NumericUpDown>(editor,"EditorValueShadows").Value=80;Find<NumericUpDown>(editor,"EditorValueHighlights").Value=40;}
                else if(tool=="Clarity")
                {Find<NumericUpDown>(editor,"EditorValueClarity").Value=80;Find<NumericUpDown>(editor,"EditorValueClarityRadius").Value=12;}
                await Preview(editor);Assert.NotEqual(initial,Pixel(editor));CheckPanel(editor);
                ViewerUi.SaveFrame(editor,$"editor-{tool}-{language}");
                var before=Find<Button>(editor,"EditorBeforeButton");
                before.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Space});
                before.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyUpEvent,Key=Key.Space});
                var draft=Pixel(editor);await Click(Find<Button>(editor,"EditorResetButton"));Assert.Equal(initial,Pixel(editor));
                if(tool=="ShadowsHighlights")
                {Find<NumericUpDown>(editor,"EditorValueShadows").Value=80;Find<NumericUpDown>(editor,"EditorValueHighlights").Value=40;}
                else if(tool=="Clarity")
                {Find<NumericUpDown>(editor,"EditorValueClarity").Value=80;Find<NumericUpDown>(editor,"EditorValueClarityRadius").Value=12;}
                else Find<NumericUpDown>(editor,"EditorValueAutoEnhance").Value=100;
                await Preview(editor);Assert.Equal(draft,Pixel(editor));
                await Click(Find<Button>(editor,"EditorApplyButton"));await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
                Assert.Equal(draft,Pixel(editor));var applied=Pixel(editor);
                await Click(Find<Button>(editor,"EditorUndoButton"));await ViewerUi.Until(()=>initial.SequenceEqual(Pixel(editor)));
                await Click(Find<Button>(editor,"EditorRedoButton"));await ViewerUi.Until(()=>applied.SequenceEqual(Pixel(editor)));
            }
            var expected=Pixel(editor);var output=Path.Combine(_folder,"enhanced.png");Assert.True(await editor.SaveEditorToAsync(output));
            editor.Close();await ViewerUi.Until(()=>owner.Title?.StartsWith("enhanced.png",StringComparison.Ordinal)==true);
            var exported=ViewerUi.Pixel(Assert.IsAssignableFrom<Bitmap>(ViewerUi.Control<Image>(owner,"Viewer").Source),20,12);
            for(var c=0;c<4;c++)Assert.InRange(Math.Abs(expected[c]-exported[c]),0,1);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));return 0;
    });

    [Fact]
    public Task RapidFullInputDraftLiveLanguagesCancelAndCloseDoNotApplyStaleResults()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,await Source());editor=await Open(owner);var initial=Pixel(editor);await Select(editor,"ShadowsHighlights");
            foreach(var value in new[]{100,-100,50,-50,25})Find<NumericUpDown>(editor,"EditorValueShadows").Value=value;
            await Preview(editor);var expected=Pixel(editor);
            foreach(var language in Picvium.Core.Localization.Languages.Supported)
            {
                await LanguageService.ApplyAsync(language.Code);await ViewerUi.Settle();
                Assert.Equal(25,Find<NumericUpDown>(editor,"EditorValueShadows").Value);Assert.Equal(expected,Pixel(editor));
            }
            ViewerUi.SaveFrame(editor,"editor-enhance-live-draft");
            await Click(Find<Button>(editor,"EditorCancelToolButton"));Assert.Equal(initial,Pixel(editor));Assert.False(editor.Title!.StartsWith('*'));
            await Select(editor,"AutoEnhance");Find<NumericUpDown>(editor,"EditorValueAutoEnhance").Value=10;
            await CloseDiscard(editor);await Task.Delay(150);Assert.False(editor.IsVisible);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });

    [Theory]
    [InlineData("ShadowsHighlights")][InlineData("Clarity")][InlineData("AutoEnhance")]
    public Task FullSizeSamplePreviewUsesThePhotoReadOnly(string tool)=>ViewerUi.Run(async()=>
    {
        var source=Path.Combine(ViewerUi.RepositoryRoot(),"SAMPLE","SAMPLE_01.jpg");var hash=SHA256.HashData(File.ReadAllBytes(source));
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source);editor=await Open(owner);await Select(editor,tool);
            if(tool=="ShadowsHighlights")
            {Find<NumericUpDown>(editor,"EditorValueShadows").Value=70;Find<NumericUpDown>(editor,"EditorValueHighlights").Value=50;}
            else if(tool=="Clarity")Find<NumericUpDown>(editor,"EditorValueClarity").Value=65;
            await Preview(editor);await ViewerUi.Settle();ViewerUi.SaveFrame(editor,$"editor-{tool}-sample");
            var bitmap=Assert.IsAssignableFrom<Bitmap>(Find<Image>(editor,"EditorImage").Source);
            Assert.True(Math.Max(bitmap.PixelSize.Width,bitmap.PixelSize.Height)<=ImageEditorSession.PreviewEdge);
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));return 0;
    });
}
