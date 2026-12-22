using Avalonia.Controls;
using Avalonia.Input;
using Picvium.App.Localization;
using static Picvium.App.Tests.EditorWindowTests;

namespace Picvium.App.Tests;

public sealed class FeatureGuideTests
{
    [Fact]
    public Task GuideCoversRegisteredActionsAndEditorToolsAndFiltersWithoutRunningCommands() => ViewerUi.Run(async () =>
    {
        var window = ViewerUi.Show();
        try
        {
            await window.Actions.ExecuteAsync("help.guide");
            await window.Actions.ExecuteAsync("help.guide");
            var guide = Assert.IsType<FeatureGuideWindow>(Assert.Single(window.OwnedWindows));
            await ViewerUi.Settle();
            foreach (var id in window.Actions.Actions.Keys)
            {
                var topic = guide.Topics[id];
                Assert.NotEmpty(topic.Name);
                Assert.NotEmpty(topic.Path);
                Assert.NotEmpty(topic.Body);
                if (id != "help.guide") Assert.NotEqual(L.T("guide.how"), topic.Body);
            }
            foreach (var tool in Enum.GetValues<EditorTool>().Where(t => t != EditorTool.None))
            {
                var key = EditorWindow.ToolKey(tool);
                Assert.Contains(L.T("editor.help." + key[7..]), guide.Topics[key].Body);
                Assert.Contains("\n\n", guide.Topics[key].Body);
            }
            Assert.Contains("Ctrl+S", guide.Topics["file.saveAs"].Key);
            var search = Find<TextBox>(guide, "GuideSearch");
            search.Text = "edit.mosaic";
            await ViewerUi.Until(() => guide.CurrentId == "edit.mosaic");
            await ViewerUi.Settle();
            Assert.Equal(L.T("guide.mosaic"), Find<TextBlock>(guide, "GuideText").Text);
            ViewerUi.SaveFrame(guide, "guide-mosaic-viewer");
            search.Text = "HLG";
            await ViewerUi.Until(() => guide.CurrentId == "guide.hdr" || guide.CurrentId == "view.statusBar");
            search.Text = "zzzz-unknown-command";
            await ViewerUi.Until(() => guide.CurrentId is null);
            ViewerUi.Key(guide, Key.Escape);
            await ViewerUi.Until(() => guide.CurrentId is not null);
            ViewerUi.Key(guide, Key.Escape);
            await ViewerUi.Until(() => !guide.IsVisible);
            Assert.True(window.IsVisible);
        }
        finally { window.Close(); }
        return 0;
    });

    [Fact]
    public Task EditorF1OpensCurrentToolWithoutChangingTheDraft() => ViewerUi.Run(async () =>
    {
        var owner = ViewerUi.Show();
        EditorWindow? editor = null;
        try
        {
            await ViewerUi.Open(owner, ViewerUi.Fixture("pillow.bmp"));
            editor = await Open(owner);
            await Select(editor, "Mosaic");
            var value = Find<NumericUpDown>(editor, "EditorValueRegionStrength");
            value.Value = 17;
            ViewerUi.Key(editor, Key.F1);
            await ViewerUi.Until(() => editor.OwnedWindows.OfType<FeatureGuideWindow>().Any());
            var guide = Assert.IsType<FeatureGuideWindow>(Assert.Single(editor.OwnedWindows));
            await ViewerUi.Settle();
            Assert.Equal("editor.mosaic", guide.CurrentId);
            Assert.Equal(L.T("editor.mosaic"), Find<TextBlock>(guide, "GuideTitle").Text);
            ViewerUi.SaveFrame(guide, "guide-mosaic-editor");
            guide.Close();
            Assert.Equal(17m, value.Value);
        }
        finally
        {
            if (editor is not null)
            {
                foreach (var child in editor.OwnedWindows.ToArray()) child.Close();
                await CloseDiscard(editor);
            }
            owner.Close();
        }
        return 0;
    });

    [Theory]
    [InlineData("pq-10.avif", "PQ")]
    [InlineData("hlg-10.avif", "HLG")]
    public Task ViewerReportsTheActualSdrRenditionAndProtectsTheSource(string file, string signal) => ViewerUi.Run(async () =>
    {
        var window = ViewerUi.Show(1100, 650);
        try
        {
            await ViewerUi.Open(window, ViewerUi.Fixture(file));
            await ViewerUi.Settle();
            var format = ViewerUi.Control<TextBlock>(window, "FormatInfo");
            Assert.Contains(signal + " → SDR", format.Text);
            Assert.Equal(L.T("guide.hdr"), ToolTip.GetTip(format));
            Assert.True(window.Actions.CanExecute("file.saveAs"));
            await window.Actions.ExecuteAsync("edit.rotateCw");
            await ViewerUi.Settle();
            Assert.False(ViewerUi.Field<Button>(window, "_quickSaveOriginalButton").IsEnabled);
            Assert.True(ViewerUi.Field<Button>(window, "_quickSaveButton").IsEnabled);
            await window.Actions.ExecuteAsync("quick.undo");
        }
        finally { window.Close(); }
        return 0;
    });
}
