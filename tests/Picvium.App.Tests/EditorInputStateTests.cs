using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorInputStateTests
{
    [Fact]
    public Task FocusAndDisabledNumericInputsUseGraphiteAndTheViewerKeepsItsLightTheme()=>ViewerUi.Run(async()=>
    {
        var owner=ViewerUi.Show();EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,ViewerUi.Fixture("pillow.bmp"));editor=await Open(owner);await Select(editor,"Brightness");
            var number=Find<NumericUpDown>(editor,"EditorValueBrightness");number.BringIntoView();await ViewerUi.Settle();
            var text=number.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name=="PART_TextBox");
            Assert.True(text.Focus());await ViewerUi.Settle();
            var border=text.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="PART_BorderElement");
            static Color ColorOf(IBrush? brush)=>Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
            Assert.Equal(Color.Parse("#20252A"),ColorOf(border.Background));Assert.Equal(Color.Parse("#00C8FF"),ColorOf(border.BorderBrush));
            ViewerUi.SaveFrame(editor,"editor-numeric-focus");
            number.IsEnabled=false;await ViewerUi.Settle();
            Assert.Equal(Color.Parse("#252A30"),ColorOf(border.Background));Assert.Equal(Color.Parse("#939EAA"),ColorOf(text.Foreground));
            ViewerUi.SaveFrame(editor,"editor-numeric-disabled");
            Assert.Equal(Color.Parse("#F4F6F9"),ColorOf(owner.Background));
            number.IsEnabled=true;
        }
        finally{if(editor is not null)await CloseDiscard(editor);owner.Close();}return 0;
    });
}
