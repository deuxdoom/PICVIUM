using Picvium.Core.Imaging;

namespace Picvium.Core.Editing;

public enum EditKind
{
    RotateLeft,
    RotateRight,
    Rotate180,
    FlipHorizontal,
    FlipVertical,
    Crop,
    Resize,
    AdjustColor,
    Sharpen,
    BlackWhite,
    Levels,
    Vibrance,
    ToneCurve,
    Blur,
    Vignette,
    Straighten,
    ShadowsHighlights,
    Clarity,
    AutoEnhance,
    NoiseReduction,
    FilmGrain,
    RedEye,
    SpotRepair,
    Mosaic,
    RegionBlur,
    Annotation,
    Watermark,
    Canvas,
    Border,
}

/// <summary>
/// One non-destructive edit step (T3, D-041). <see cref="Area"/> (crop) and <see cref="Size"/> (resize) are in the
/// pixel coordinates of the image the step applies to, i.e. after all earlier steps.
/// </summary>
public sealed record ImageEdit(EditKind Kind, PixelRect Area = default, ImagePixelSize Size = default, ColorAdjustments? Adjustments = null,
    ResizeFilter Resampling = ResizeFilter.Lanczos, SharpenSettings? Sharpening = null, BlackWhiteSettings? Monochrome = null,
    LevelsSettings? InputLevels = null, VibranceSettings? AdaptiveSaturation = null,
    CurveSettings? Curve = null, BlurSettings? Gaussian = null, VignetteSettings? VignetteMask = null, StraightenSettings? Straightening = null,
    ShadowsHighlightsSettings? ToneRecovery = null, ClaritySettings? LocalContrast = null, AutoEnhanceSettings? Enhancement = null,
    NoiseReductionSettings? Denoising = null, FilmGrainSettings? Grain = null,
    RedEyeSettings? RedEyes = null, SpotRepairSettings? Repair = null, RegionEffectSettings? Region = null,
    AnnotationSettings? Drawing = null, WatermarkSettings? WatermarkText = null, CanvasSettings? CanvasSize = null, BorderSettings? BorderFrame = null)
{
    public static ImageEdit RotateLeft { get; } = new(EditKind.RotateLeft);
    public static ImageEdit RotateRight { get; } = new(EditKind.RotateRight);
    public static ImageEdit Rotate180 { get; } = new(EditKind.Rotate180);
    public static ImageEdit FlipHorizontal { get; } = new(EditKind.FlipHorizontal);
    public static ImageEdit FlipVertical { get; } = new(EditKind.FlipVertical);

    public static ImageEdit Crop(PixelRect area) => new(EditKind.Crop, Area: area);

    public static ImageEdit Resize(ImagePixelSize size, ResizeFilter resampling = ResizeFilter.Lanczos)
    {
        if (!Enum.IsDefined(resampling)) throw new ArgumentOutOfRangeException(nameof(resampling));
        return new(EditKind.Resize, Size: size, Resampling: resampling);
    }

    public static ImageEdit AdjustColor(ColorAdjustments adjustments)
    {
        adjustments.Validate();
        return new(EditKind.AdjustColor, Adjustments: adjustments);
    }

    public static ImageEdit Sharpen(SharpenSettings settings)
    { settings.Validate(); return new(EditKind.Sharpen, Sharpening: settings); }

    public static ImageEdit BlackWhite(BlackWhiteSettings settings)
    { settings.Validate(); return new(EditKind.BlackWhite, Monochrome: settings); }

    public static ImageEdit Levels(LevelsSettings settings)
    { settings.Validate(); return new(EditKind.Levels, InputLevels: settings); }

    public static ImageEdit Vibrance(VibranceSettings settings)
    { settings.Validate(); return new(EditKind.Vibrance, AdaptiveSaturation: settings); }

    public static ImageEdit ToneCurve(CurveSettings settings)
    { settings.Validate(); return new(EditKind.ToneCurve, Curve: settings); }

    public static ImageEdit Blur(BlurSettings settings)
    { settings.Validate(); return new(EditKind.Blur, Gaussian: settings); }

    public static ImageEdit Vignette(VignetteSettings settings)
    { settings.Validate(); return new(EditKind.Vignette, VignetteMask: settings); }

    public static ImageEdit Straighten(StraightenSettings settings)
    { settings.Validate(); return new(EditKind.Straighten, Straightening: settings); }

    public static ImageEdit ShadowsHighlights(ShadowsHighlightsSettings settings)
    { settings.Validate(); return new(EditKind.ShadowsHighlights, ToneRecovery: settings); }

    public static ImageEdit Clarity(ClaritySettings settings)
    { settings.Validate(); return new(EditKind.Clarity, LocalContrast: settings); }

    public static ImageEdit AutoEnhance(AutoEnhanceSettings settings)
    { settings.Validate(); return new(EditKind.AutoEnhance, Enhancement: settings); }

    public static ImageEdit NoiseReduction(NoiseReductionSettings settings)
    { settings.Validate(); return new(EditKind.NoiseReduction, Denoising: settings); }

    public static ImageEdit FilmGrain(FilmGrainSettings settings)
    { settings.Validate(); return new(EditKind.FilmGrain, Grain: settings); }

    public static ImageEdit RedEye(RedEyeSettings settings)
    { settings.Validate(); return new(EditKind.RedEye, RedEyes: settings); }

    public static ImageEdit SpotRepair(SpotRepairSettings settings)
    { settings.Validate(); return new(EditKind.SpotRepair, Repair: settings); }

    public static ImageEdit Mosaic(RegionEffectSettings settings)
    { settings.Validate(); return new(EditKind.Mosaic, Region: settings); }

    public static ImageEdit RegionBlur(RegionEffectSettings settings)
    { settings.Validate(); return new(EditKind.RegionBlur, Region: settings); }
    public static ImageEdit Annotate(AnnotationSettings settings) { settings.Validate(); return new(EditKind.Annotation,Drawing:settings); }
    public static ImageEdit Watermark(WatermarkSettings settings) { settings.Validate(); return new(EditKind.Watermark,WatermarkText:settings); }
    public static ImageEdit Canvas(CanvasSettings settings) { settings.Validate(); return new(EditKind.Canvas,CanvasSize:settings); }
    public static ImageEdit Border(BorderSettings settings) { settings.Validate(); return new(EditKind.Border,BorderFrame:settings); }

    public ImagePixelSize SizeAfter(ImagePixelSize size) => Kind switch
    {
        EditKind.RotateLeft or EditKind.RotateRight => new ImagePixelSize(size.Height, size.Width),
        EditKind.Crop => new ImagePixelSize(Area.Width, Area.Height),
        EditKind.Resize => Size,
        EditKind.Canvas => (CanvasSize ?? throw new ArgumentException("Missing canvas settings.")).Target,
        EditKind.Border => new(checked(size.Width+2*(BorderFrame?.Thickness ?? throw new ArgumentException("Missing border settings."))),checked(size.Height+2*BorderFrame.Thickness)),
        EditKind.Straighten => (Straightening ?? throw new ArgumentException("Missing straighten parameters.")).OutputSize(size),
        _ => size,
    };
}

/// <summary>The applied edit steps with undo/redo. A new step after an undo drops the steps that were undone.</summary>
public sealed class EditHistory
{
    private readonly List<ImageEdit> _applied = [];
    private readonly Stack<ImageEdit> _undone = new();

    public IReadOnlyList<ImageEdit> Edits => _applied;

    public bool CanUndo => _applied.Count > 0;

    public bool CanRedo => _undone.Count > 0;

    /// <summary>Any step applied (even if a later step happens to undo it visually).</summary>
    public bool IsModified => _applied.Count > 0;

    public void Apply(ImageEdit edit)
    {
        _applied.Add(edit);
        _undone.Clear();
    }

    public bool Undo()
    {
        if (!CanUndo)
            return false;
        _undone.Push(_applied[^1]);
        _applied.RemoveAt(_applied.Count - 1);
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo)
            return false;
        _applied.Add(_undone.Pop());
        return true;
    }

    public void Clear()
    {
        _applied.Clear();
        _undone.Clear();
    }

    public EditHistorySnapshot Capture() => new(_applied.ToArray(), _undone.ToArray());

    public void Restore(EditHistorySnapshot snapshot)
    {
        _applied.Clear(); _applied.AddRange(snapshot.Applied);
        _undone.Clear();
        foreach (var edit in snapshot.Undone.Reverse()) _undone.Push(edit);
    }

    public ImagePixelSize SizeAfter(ImagePixelSize original) => _applied.Aggregate(original, (size, edit) => edit.SizeAfter(size));
}

public sealed record EditHistorySnapshot(IReadOnlyList<ImageEdit> Applied, IReadOnlyList<ImageEdit> Undone);

/// <summary>Export/resize filtering, independent of display zoom interpolation and the AI engine.</summary>
public enum ResizeFilter { Lanczos, Nearest, Bilinear, Bicubic }
