using Avalonia.Controls;
using Picvium.App;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class EditorDecorationUiTests : IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("picvium-decoration-ui-").FullName;
    public void Dispose()=>Directory.Delete(_root,true);
    [Fact]
    public Task AnnotationBorderCanvasAndPresetShareUndoAndFullResolutionExport() => ViewerUi.Run(async()=>
    {
        var source=Path.Combine(_root,"source.bmp"); File.Copy(ViewerUi.Fixture("pillow.bmp"),source); var owner=ViewerUi.Show(); EditorWindow? editor=null;
        try
        {
            await ViewerUi.Open(owner,source); editor=await Open(owner);
            await Select(editor,"Annotation"); Find<ComboBox>(editor,"EditorAnnotationKind").SelectedIndex=2;
            Find<CheckBox>(editor,"EditorAnnotationFilled").IsChecked=true; Find<TextBox>(editor,"EditorDecorationColor").Text="#00FFFF";
            await Click(Find<Button>(editor,"EditorApplyButton")); await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled);
            await Select(editor,"Border"); Find<NumericUpDown>(editor,"EditorValueBorderWidth").Value=4;
            await Click(Find<Button>(editor,"EditorApplyButton")); await ViewerUi.Until(()=>Find<TextBlock>(editor,"EditorDimensions").Text!.StartsWith("72 × 56"));
            await Select(editor,"Canvas"); Find<NumericUpDown>(editor,"EditorValueCanvasWidth").Value=80; Find<NumericUpDown>(editor,"EditorValueCanvasHeight").Value=64;
            await Click(Find<Button>(editor,"EditorApplyButton")); await ViewerUi.Until(()=>Find<TextBlock>(editor,"EditorDimensions").Text!.StartsWith("80 × 64"));
            await Click(Find<Button>(editor,"EditorUndoButton")); await ViewerUi.Until(()=>Find<TextBlock>(editor,"EditorDimensions").Text!.StartsWith("72 × 56"));
            await Select(editor,"Presets"); Find<ComboBox>(editor,"EditorAdjustmentPreset").SelectedIndex=4; await Click(Find<Button>(editor,"EditorApplyButton"));
            await ViewerUi.Until(()=>Find<Button>(editor,"EditorSaveButton").IsEnabled); ViewerUi.SaveFrame(editor,"p2-editor-decorations");
            Assert.True(await editor.SaveEditorToAsync(Path.Combine(_root,"decorated.png")));
        }
        finally
        {
            if(editor is not null)
            {
                // Preserve the actual failing assertion; close an outstanding draft question before teardown.
                foreach(var question in editor.OwnedWindows.OfType<ChoiceDialog>().ToArray()) question.Close(1);
                typeof(EditorWindow).GetField("_closeConfirmed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(editor,true);
                editor.Close(); await Task.Yield();
            }
            owner.Close();
        }
        return 0;
    });
}
