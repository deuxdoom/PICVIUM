using Avalonia.Controls;
using Avalonia.Media;
using Picvium.App.Localization;
using Picvium.Core.Editing;

namespace Picvium.App;

internal partial class EditorWindow
{
    private double _regionStrength = RegionEffectSettings.DefaultStrength;

    private void BuildEditorRegionTool()
    {
        if (_basis is null) return;
        _applyCropButton = null;
        if (_effectDraft?.Region is { } region) _regionStrength = region.Strength;
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        Loc.SetKey(hint, "editor.regionHint"); EditorToolPanel.Children.Add(hint);
        AddAdjustment("RegionStrength", "editor.regionStrength", RegionEffectSettings.MinimumStrength,
            RegionEffectSettings.MaximumStrength, RegionEffectSettings.DefaultStrength, 1,
            () => _regionStrength, value => { _regionStrength = value; SyncEditorRegionDraft(preview: false); });
        BuildEditorSelectionInputs();
        UpdateEditorCropOverlay();
    }

    private ImageEdit? EditorRegionEdit() => _editorCropArea.Width < 1 || _editorCropArea.Height < 1 ? null
        : _tool == EditorTool.Mosaic ? ImageEdit.Mosaic(new(_editorCropArea, _regionStrength))
        : ImageEdit.RegionBlur(new(_editorCropArea, _regionStrength));

    private void SyncEditorRegionDraft(bool preview = true)
    {
        if (!RegionActive) return;
        _effectDraft = EditorRegionEdit();
        UpdateEditorState();
        if (preview) _ = PreviewEditorDraftAsync();
    }
}
