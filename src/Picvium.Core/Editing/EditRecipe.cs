using System.Text.Json;

namespace Picvium.Core.Editing;

/// <summary>Versioned data only; recipes contain no paths, code, plugins or commands.</summary>
public sealed record EditRecipe
{
    public string Format { get; init; } = "PICVIUM.recipe";
    public int Version { get; init; } = 1;
    public IReadOnlyList<ImageEdit> Steps { get; init; } = [];
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 32 };
    public const int MaximumBytes = 1 << 20;
    public byte[] Serialize() { Validate(); return JsonSerializer.SerializeToUtf8Bytes(this, Json); }
    public static EditRecipe Parse(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) throw new ArgumentException("Recipe is too large.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("format", out var kind)
            || kind.GetString() != "PICVIUM.recipe") throw new ArgumentException("This is not a PICVIUM recipe.");
        var result = JsonSerializer.Deserialize<EditRecipe>(bytes, Json) ?? throw new ArgumentException("Empty recipe.");
        result.Validate(); return result with { Steps = result.Steps.ToArray() };
    }
    public void Validate()
    {
        if (Format != "PICVIUM.recipe" || Version != 1 || Steps is null || Steps.Count > 100) throw new ArgumentException("Unsupported recipe version or step count.");
        foreach (var edit in Steps)
        {
            if (edit is null || !Enum.IsDefined(edit.Kind) || !Enum.IsDefined(edit.Resampling)) throw new ArgumentException("Unknown recipe step.");
            switch (edit.Kind)
            {
                case EditKind.Crop:
                    if (edit.Area.X < 0 || edit.Area.Y < 0 || edit.Area.Width <= 0 || edit.Area.Height <= 0) throw new ArgumentException("Invalid recipe crop."); break;
                case EditKind.Resize:
                    if (edit.Size.IsEmpty || edit.Size.Width > 65535 || edit.Size.Height > 65535 || edit.Size.PixelCount > 400_000_000) throw new ArgumentException("Invalid recipe resize."); break;
                case EditKind.AdjustColor: (edit.Adjustments ?? throw Missing()).Validate(); break;
                case EditKind.Sharpen: (edit.Sharpening ?? throw Missing()).Validate(); break;
                case EditKind.BlackWhite: (edit.Monochrome ?? throw Missing()).Validate(); break;
                case EditKind.Levels: (edit.InputLevels ?? throw Missing()).Validate(); break;
                case EditKind.Vibrance: (edit.AdaptiveSaturation ?? throw Missing()).Validate(); break;
                case EditKind.ToneCurve: (edit.Curve ?? throw Missing()).Validate(); break;
                case EditKind.Blur: (edit.Gaussian ?? throw Missing()).Validate(); break;
                case EditKind.Vignette: (edit.VignetteMask ?? throw Missing()).Validate(); break;
                case EditKind.Straighten: (edit.Straightening ?? throw Missing()).Validate(); break;
                case EditKind.ShadowsHighlights: (edit.ToneRecovery ?? throw Missing()).Validate(); break;
                case EditKind.Clarity: (edit.LocalContrast ?? throw Missing()).Validate(); break;
                case EditKind.AutoEnhance: (edit.Enhancement ?? throw Missing()).Validate(); break;
                case EditKind.NoiseReduction: (edit.Denoising ?? throw Missing()).Validate(); break;
                case EditKind.FilmGrain: (edit.Grain ?? throw Missing()).Validate(); break;
                case EditKind.RedEye: (edit.RedEyes ?? throw Missing()).Validate(); break;
                case EditKind.SpotRepair: (edit.Repair ?? throw Missing()).Validate(); break;
                case EditKind.Mosaic or EditKind.RegionBlur: (edit.Region ?? throw Missing()).Validate(); break;
                case EditKind.Annotation: (edit.Drawing ?? throw Missing()).Validate(); break;
                case EditKind.Watermark: (edit.WatermarkText ?? throw Missing()).Validate(); break;
                case EditKind.Canvas: (edit.CanvasSize ?? throw Missing()).Validate(); break;
                case EditKind.Border: (edit.BorderFrame ?? throw Missing()).Validate(); break;
            }
        }
    }
    private static ArgumentException Missing() => new("Missing recipe parameters.");
}
