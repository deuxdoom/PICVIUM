using Picvium.App.Localization;

namespace Picvium.App;

internal partial class EditorWindow
{
    /// <summary>Keep the short in-panel tip and add the actual workflow for the full guide.</summary>
    internal static string GuideDetails(EditorTool tool)
    {
        if (tool == EditorTool.None) return "";
        var summary = L.T("editor.help." + ToolKey(tool)[7..]);
        string Inputs(params string[] controls) => L.F("editor.guide.inputs", string.Join(", ", controls.Select(key => L.T("editor." + key))));
        static string Join(params string[] lines) => string.Join(" ", lines.Where(line => line.Length > 0));
        var action = tool switch
        {
            EditorTool.Crop => L.T("editor.guide.crop"),
            EditorTool.Resize => Join(L.T("editor.guide.resize"), L.T("editor.resizeNote")),
            EditorTool.Rotate or EditorTool.Flip => L.T("editor.guide.direct"),
            EditorTool.Exposure or EditorTool.Brightness or EditorTool.Contrast or EditorTool.Gamma =>
                Join(Inputs(ToolKey(tool)[7..]), L.T("editor.guide.tone")),
            EditorTool.ShadowsHighlights => Join(Inputs("shadows", "highlights"), L.T("editor.guide.tone")),
            EditorTool.Hue or EditorTool.Saturation or EditorTool.Lightness => Join(Inputs(ToolKey(tool)[7..]), L.T("editor.guide.color")),
            EditorTool.WhiteBalance => Join(Inputs("temperature", "tint"), L.T("editor.guide.white")),
            EditorTool.Vibrance => Join(Inputs("amount"), L.T("editor.guide.color")),
            EditorTool.BlackWhite => Join(Inputs("redWeight", "greenWeight", "blueWeight"), L.T("editor.guide.tone")),
            EditorTool.Levels => Join(Inputs("blackPoint", "whitePoint", "midGamma"), L.T("editor.guide.levels")),
            EditorTool.ToneCurve => Join(L.T("editor.curveHint"), L.T("editor.guide.tone")),
            EditorTool.Sharpen => Join(Inputs("amount", "radius", "threshold"), L.T("editor.guide.detail")),
            EditorTool.Blur => Join(Inputs("radius"), L.T("editor.guide.detail")),
            EditorTool.Clarity => Join(Inputs("amount", "radius"), L.T("editor.guide.detail")),
            EditorTool.NoiseReduction => Join(Inputs("amount", "detailPreservation"), L.T("editor.guide.detail")),
            EditorTool.FilmGrain => Join(Inputs("amount", "grainSize", "grainSeed"), L.T("editor.guide.grain")),
            EditorTool.Vignette => Inputs("vignetteAmount", "centerX", "centerY", "vignetteRadius", "feather"),
            EditorTool.Straighten => Join(Inputs("angle"), L.T("editor.guide.straighten")),
            EditorTool.AutoEnhance => Join(Inputs("amount"), L.T("editor.guide.color")),
            EditorTool.RedEye => Join(L.T("editor.redEyeHint"), L.T("editor.guide.local")),
            EditorTool.SpotRepair => Join(L.T("editor.spotRepairHint"), L.T("editor.guide.local")),
            EditorTool.Mosaic or EditorTool.RegionBlur => Join(L.T("editor.guide.region"), L.T("editor.regionHint")),
            EditorTool.Annotation => L.T("editor.guide.annotation"),
            EditorTool.Watermark => L.T("editor.guide.watermark"),
            EditorTool.Canvas or EditorTool.Border => L.T("editor.guide.fill"),
            EditorTool.Eyedropper => L.T("editor.guide.eyedropper"),
            EditorTool.Presets => Join(L.T("editor.guide.presets"), L.T("recipe.note")),
            EditorTool.AiUpscale => L.T("editor.guide.ai"),
            _ => throw new ArgumentOutOfRangeException(nameof(tool)),
        };
        var finish = tool switch
        {
            EditorTool.Eyedropper or EditorTool.AiUpscale => "",
            EditorTool.Crop or EditorTool.Resize or EditorTool.Rotate or EditorTool.Flip or EditorTool.Mosaic or EditorTool.RegionBlur
                => L.T("editor.guide.save"),
            _ => Join(L.T("editor.guide.apply"), L.T("editor.guide.save")),
        };
        return string.Join("\n\n", new[] { summary, action, finish }.Where(line => line.Length > 0));
    }
}
