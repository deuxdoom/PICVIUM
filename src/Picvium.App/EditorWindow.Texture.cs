using Picvium.Core.Editing;

namespace Picvium.App;

internal partial class EditorWindow
{
    private void BuildEditorNoiseReductionTool()
    {
        var settings = _effectDraft?.Denoising ?? new();
        void Change(NoiseReductionSettings value)
        { settings = value; _effectDraft = value.Amount == 0 ? null : ImageEdit.NoiseReduction(value); }
        AddAdjustment("NoiseReduction", "editor.amount", 0, 100, 0, 1, () => settings.Amount, v => Change(settings with { Amount = v }));
        AddAdjustment("Detail", "editor.detailPreservation", 0, 100, 50, 1, () => settings.Detail, v => Change(settings with { Detail = v }));
    }

    private void BuildEditorFilmGrainTool()
    {
        var settings = _effectDraft?.Grain ?? new();
        void Change(FilmGrainSettings value)
        { settings = value; _effectDraft = value.Amount == 0 ? null : ImageEdit.FilmGrain(value); }
        AddAdjustment("FilmGrain", "editor.amount", 0, 100, 0, 1, () => settings.Amount, v => Change(settings with { Amount = v }));
        AddAdjustment("GrainSize", "editor.grainSize", 1, 10, 1, .1, () => settings.Size, v => Change(settings with { Size = v }));
        AddAdjustment("GrainSeed", "editor.grainSeed", 0, uint.MaxValue, 1337, 1, () => settings.Seed, v => Change(settings with { Seed = (uint)v }));
    }
}
