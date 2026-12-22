using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Picvium.App.Localization;
using Picvium.Core.Editing;
using Picvium.Imaging;

namespace Picvium.App;

internal partial class EditorWindow
{
    private async void OnSaveRecipe(object? sender, RoutedEventArgs e)
    {
        if (!Ready) return;
        if (HasDraft) { await CommitEditorDraftAsync(); if (HasDraft) return; }
        if (HasPendingCrop) { await CommitEditorCropAsync(); if (HasPendingCrop) return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = L.T("recipe.save"),
            SuggestedFileName = "recipe.pvrecipe", DefaultExtension = "pvrecipe", ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("PICVIUM recipe") { Patterns = ["*.pvrecipe"] }] });
        if (file?.TryGetLocalPath() is not { } path || _closed || _session?.IsOriginalPath(path) == true) return;
        try { await EditRecipeStorage.SaveAsync(path, new EditRecipe { Steps = _edits.Edits.ToArray() }, true, _lifetime.Token); EditorStatus.Text = L.F("recipe.steps", _edits.Edits.Count); }
        catch (Exception ex) { if (!_closed) EditorStatus.Text = ex.Message; }
    }
    private async void OnLoadRecipe(object? sender, RoutedEventArgs e)
    {
        if (!Ready || HasDraft || HasPendingCrop) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L.T("recipe.load"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PICVIUM recipe") { Patterns = ["*.pvrecipe", "*.json"] }] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path || !Ready) return;
        try { await ApplyRecipeAsync(await EditRecipeStorage.LoadAsync(path, _lifetime.Token)); }
        catch (Exception ex) { if (!_closed) EditorStatus.Text = ex.Message; }
    }
    internal async Task<bool> ApplyRecipeAsync(EditRecipe recipe)
    {
        if (!Ready || HasDraft || HasPendingCrop) return false;
        recipe.Validate(); var checkpoint = _edits.Capture();
        foreach (var step in recipe.Steps) _edits.Apply(step);
        var render = RenderEditorHistoryAsync(); _rendering = render;
        var success = await render; if (!success) _edits.Restore(checkpoint);
        RefreshEditorTool(); return success;
    }
}
