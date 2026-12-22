using Picvium.Core.Editing;

namespace Picvium.App;

internal partial class EditorWindow
{
    private void BuildEditorShadowsHighlightsTool()
    {
        var settings = _effectDraft?.ToneRecovery ?? new();
        void Change(ShadowsHighlightsSettings value)
        { settings = value; _effectDraft = value.IsNeutral ? null : ImageEdit.ShadowsHighlights(value); }
        AddAdjustment("Shadows", "editor.shadows", -100, 100, 0, 1, () => settings.Shadows, v => Change(settings with { Shadows = v }));
        AddAdjustment("Highlights", "editor.highlights", -100, 100, 0, 1, () => settings.Highlights, v => Change(settings with { Highlights = v }));
    }

    private void BuildEditorClarityTool()
    {
        var settings = _effectDraft?.LocalContrast ?? new();
        void Change(ClaritySettings value)
        { settings = value; _effectDraft = value.Amount == 0 ? null : ImageEdit.Clarity(value); }
        AddAdjustment("Clarity", "editor.clarity", -100, 100, 0, 1, () => settings.Amount, v => Change(settings with { Amount = v }));
        AddAdjustment("ClarityRadius", "editor.radius", 5, 100, 24, 1, () => settings.Radius, v => Change(settings with { Radius = v }));
    }

    private void BuildEditorAutoEnhanceTool()
    {
        var settings = _effectDraft?.Enhancement ?? new();
        AddAdjustment("AutoEnhance", "editor.amount", 0, 100, 0, 1, () => settings.Amount, v =>
        {
            settings = settings with { Amount = v };
            _effectDraft = v == 0 ? null : ImageEdit.AutoEnhance(settings);
        });
    }
}
