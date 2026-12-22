using Picvium.App.Localization;
using Picvium.App.Platform;

namespace Picvium.App;

public partial class MainWindow
{
    internal IEnumerable<FeatureGuideWindow.Topic> ViewerTopics()
    {
        // Include conditional commands (e.g. animation playback) even with no document open.
        var paths = ShortcutsWindow.MenuPaths(MainMenu, includeHidden: true);
        var quickPath = L.T("viewer.quickEdit");
        foreach (var action in Actions.Actions.Values)
        {
            var id = action.Id;
            var name = CleanActionName(action.DisplayName());
            var path = paths.GetValueOrDefault(id, "");
            var end = path.LastIndexOf(" > ", StringComparison.Ordinal);
            if (end > 0) path = path[..end];
            else path = id switch
            {
                "edit.mode" => L.T("toolbar.name"),
                "view.exitMode" => CleanActionName(L.T("menu.view")),
                "app.iconTheme" or "app.iconThemeFolder" => CleanActionName(L.T("menu.tools")),
                "quick.undo" or "quick.redo" => quickPath,
                _ => path,
            };
            var keys = string.Join(" · ", _actionGestures[id].Select(ShortcutText.Of).Distinct());
            var (text, note) = Instructions(id);
            yield return new(id, name, path, keys, text, note);
        }
        yield return new("guide.hdr", "HDR → SDR", CleanActionName(L.T("menu.view.statusBar")), "",
            L.T("guide.hdr"), L.T("guide.hdrSave"));
        yield return new("guide.recipe", L.T("recipe.save") + " · " + L.T("recipe.load"), L.T("editor.open"), "",
            L.T("editor.presetNote"), L.T("recipe.note"));
    }

    private static (string Body, string? Note) Instructions(string id) => id switch
    {
        "file.open" or "file.openFolder" => (L.T("guide.open"), L.T("guide.navigate")),
        "file.reload" => (L.T("guide.reload"), L.T("guide.save")),
        "file.recentFiles" or "file.recentFolders" or "file.clearRecent" => (L.T("guide.recent"), null),
        "file.rename" or "file.copyTo" or "file.moveTo" or "file.copyPath" or "tools.reveal" => (L.T("guide.manage"), null),
        "file.delete" => (L.T("guide.delete"), null),
        "file.pasteImage" or "edit.copyImage" => (L.T("guide.clipboard"), L.T("save.keepSource")),
        "file.saveAs" => (L.T("guide.save"), L.T("editor.rasterNote")),
        "app.exit" => (L.T("guide.exit"), L.T("guide.save")),
        "nav.prev" or "nav.next" or "nav.first" or "nav.last" or "view.thumbnails" => (L.T("guide.navigate"), L.T("guide.pages")),
        "edit.mode" => (L.T("guide.edit"), L.T("guide.editorF1")),
        "edit.resize" => (EditorWindow.GuideDetails(EditorTool.Resize), L.T("guide.editorF1")),
        "edit.crop" => (EditorWindow.GuideDetails(EditorTool.Crop), L.T("guide.editorF1")),
        "edit.mosaic" => (L.T("guide.mosaic"), L.T("viewer.mosaicHint")),
        "edit.rotateCcw" or "edit.rotateCw" or "edit.rotate180" => (L.T("editor.help.rotate") + " " + L.T("guide.quick"), L.T("guide.jpeg")),
        "edit.flipHorizontal" or "edit.flipVertical" => (L.T("editor.help.flip") + " " + L.T("guide.quick"), L.T("guide.jpeg")),
        "quick.undo" or "quick.redo" => (L.T("guide.quick"), L.T("guide.save")),
        "jpeg.rotateLeft" or "jpeg.rotateRight" or "jpeg.flipHorizontal" or "jpeg.flipVertical" => (L.T("guide.jpeg"), L.T("save.keepSource")),
        "ai.upscale" => (EditorWindow.GuideDetails(EditorTool.AiUpscale), L.T("upscale.model.photoHint") + "\n" + L.T("upscale.model.illustrationHint")),
        "batch.convert" => (L.T("guide.batch"), L.T("batch.aiNote")),
        "view.zoomIn" or "view.zoomOut" or "view.fit" or "view.actualSize" or "view.smooth" => (L.T("guide.zoom"), L.T("editor.resizeNote")),
        "view.slideshow" or "view.slideshowPause" or "view.slideshowStop" => (L.T("guide.slides"), L.T("guide.navigate")),
        "view.fullScreen" or "view.exitMode" or "view.exifOverlay" => (L.T("guide.screen"), L.T("guide.bars")),
        "view.toolBar" or "view.autoHideMenu" or "view.statusBar" => (L.T("guide.bars"), L.T(id == "view.statusBar" ? "guide.hdr" : "guide.toolbar")),
        "view.compare" => (L.T("guide.compare"), L.T("compare.help")),
        "view.histogram" or "view.pixelInspector" => (L.T("guide.inspect"), L.T("viewer.histogramNote")),
        "view.playPause" or "animation.previousFrame" or "animation.nextFrame" or "animation.speed" or "animation.saveFrame"
            => (L.T("guide.animation"), L.T("save.keepSource")),
        "view.previousPage" or "view.nextPage" => (L.T("guide.pages"), L.T("editor.rasterNote")),
        "panel.metadata" => (L.T("guide.metadata"), L.T("meta.writeFormats") + "\n" + L.T("meta.ratingHelp") + "\n" + L.T("meta.keywordsHelp")),
        "tools.fileAssociations" => (L.T("assoc.policy"), L.T("assoc.registeredOpen")),
        "app.commandPalette" => (L.T("guide.palette"), L.T("palette.hint")),
        "app.customizeToolbar" => (L.T("guide.toolbar"), L.T("guide.bars")),
        "app.settings" => (L.T("guide.settings"), L.T("settings.metadataNote")),
        "app.iconTheme" or "app.iconThemeFolder" => (L.T("guide.theme"), L.T("guide.toolbar")),
        "help.guide" => (L.T("guide.how"), L.T("guide.editorF1")),
        "help.shortcuts" => (L.T("shortcuts.hint"), L.T("guide.keys")),
        "help.homepage" or "help.about" => (L.T("guide.about"), L.T("guide.update")),
        "help.updates" => (L.T("guide.update"), L.T("update.preserve")),
        _ when id.StartsWith("app.language.", StringComparison.Ordinal) => (L.T("guide.language"), L.T("guide.settings")),
        _ when id.StartsWith("tools.wallpaper", StringComparison.Ordinal) => (L.T("guide.wallpaper"), null),
        _ => (L.T("guide.how"), null),
    };
}
