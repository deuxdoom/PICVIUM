using Avalonia.Controls;
using Avalonia.VisualTree;
using Picvium.App;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class MetadataEditUiTests:IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("picvium-meta-ui-").FullName;
    public void Dispose()=>Directory.Delete(_root,true);
    [Fact]
    public Task OriginalMetadataRequiresConfirmationAndRemainsEditableAfterSave()=>ViewerUi.Run(async()=>
    {
        var path=Path.Combine(_root,"source.jpg"); File.Copy(ViewerUi.Fixture("metadata-independent.jpg"),path); var owner=ViewerUi.Show();
        try
        {
            await ViewerUi.Open(owner,path); await owner.Actions.ExecuteAsync("panel.metadata");
            await ViewerUi.Until(()=>owner.GetVisualDescendants().OfType<Button>().Any(b=>b.Name=="MetadataEdit"));
            var edit=owner.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="MetadataEdit"); await Click(edit);
            await ViewerUi.Until(()=>owner.OwnedWindows.OfType<MetadataEditWindow>().Any()); var window=owner.OwnedWindows.OfType<MetadataEditWindow>().Single();
            await ViewerUi.Until(()=>window.GetVisualDescendants().OfType<NumericUpDown>().Any(n=>n.Name=="MetadataRating"));
            await ViewerUi.Settle();
            var ratingInput=window.GetVisualDescendants().OfType<NumericUpDown>().SingleOrDefault(n=>n.Name=="MetadataRating");
            var keywordsInput=window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(n=>n.Name=="MetadataKeywords");
            Assert.True(ratingInput is not null && keywordsInput is not null,"Input tree: "+string.Join(",",window.GetVisualDescendants().OfType<Control>().Where(c=>c.Name is not null).Select(c=>c.GetType().Name+":"+c.Name)));
            ratingInput!.Value=4; keywordsInput!.Text="Picvium\n사진";
            var apply=window.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>b.Name=="MetadataEditApply");
            Assert.True(apply is not null,"Missing apply; buttons: "+string.Join(",",window.GetVisualDescendants().OfType<Button>().Select(b=>b.Name)));
            ViewerUi.SaveFrame(window,"p2-metadata-before-apply");
            await Click(apply!); await ViewerUi.Until(()=>owner.OwnedWindows.OfType<ChoiceDialog>().Any());
            var confirm=owner.OwnedWindows.OfType<ChoiceDialog>().Single(); await Click(Find<Button>(confirm,"ChoiceButton0"));
            await ViewerUi.Until(()=>edit.IsEnabled && owner.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t=>t.Name=="MetadataRatingValue").Text=="4");
            ViewerUi.SaveFrame(owner,"p2-metadata-confirmed"); Assert.Empty(Directory.GetFiles(_root,"*.tmp"));
        }
        finally { foreach(var window in owner.OwnedWindows.ToArray()) window.Close(); owner.Close(); }
        return 0;
    });
}
