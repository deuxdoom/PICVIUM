using System.Globalization;
using System.Text.RegularExpressions;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Core.Batch;

public sealed record BatchNameData(DateTime? ModifiedAt = null, DateTime? CapturedAt = null, string? Make = null, string? Model = null);

public sealed record BatchNaming(string Template = "{name}", bool UseCaptureDate = false)
{
    public string Expand(string source, int index, BatchNameData? data)
    {
        if (Template.Length is 0 or > 240) throw new ArgumentException("A name pattern must have 1–240 characters.");
        var date = UseCaptureDate ? data?.CapturedAt : data?.ModifiedAt;
        var offset = 0;
        var result = Regex.Replace(Template, @"\{([^{}]+)\}", match =>
        {
            // Only validate the template. Source names and camera metadata can contain literal braces.
            if (Template.AsSpan(offset, match.Index - offset).IndexOfAny('{', '}') >= 0)
                throw new ArgumentException("Unbalanced file-name token.");
            offset = match.Index + match.Length;
            var parts = match.Groups[1].Value.Split(':', 2);
            return parts[0] switch
            {
                "name" when parts.Length == 1 => Path.GetFileNameWithoutExtension(source),
                "index" => index.ToString(parts.Length == 2 && Regex.IsMatch(parts[1], "^0{1,8}$") ? parts[1] : "0000", CultureInfo.InvariantCulture),
                "date" => date?.ToString(parts.Length == 2 && parts[1] is "yyyyMMdd" or "yyyy-MM-dd" or "yyyyMMdd_HHmmss" or "yyyy-MM-dd_HH-mm-ss" or "yyyy" or "MM" or "dd"
                    ? parts[1] : "yyyyMMdd", CultureInfo.InvariantCulture) ?? "unknown",
                "make" when parts.Length == 1 => SafeTag(data?.Make),
                "model" when parts.Length == 1 => SafeTag(data?.Model),
                _ => throw new ArgumentException("Unknown file-name token: " + match.Value),
            };
        }, RegexOptions.CultureInvariant);
        if (Template.AsSpan(offset).IndexOfAny('{', '}') >= 0) throw new ArgumentException("Unbalanced file-name token.");
        return result;
    }
    private static string SafeTag(string? value) => string.IsNullOrWhiteSpace(value) ? "unknown"
        : new string(value.Trim().Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c).Take(80).ToArray()).TrimEnd('.', ' ');
}

/// <summary>Explicit batch steps; regular resizing and AI inference remain separate operations.</summary>
public sealed record BatchRunOptions
{
    public int MaximumSide { get; init; }
    public bool Enlarge { get; init; }
    public int QuarterTurns { get; init; }
    public bool PreserveMetadata { get; init; }
    public int Workers { get; init; } = 1;
    public ResizeFilter Resampling { get; init; } = ResizeFilter.Lanczos;
    public IReadOnlyList<ImageEdit> Recipe { get; init; } = [];
    public int AiScale { get; init; }
    public UpscaleModel AiModel { get; init; }
    public ImageSaveOptions Encoding { get; init; } = new();
    public void Validate()
    {
        if (MaximumSide is < 0 or > 65535 || QuarterTurns is < 0 or > 3 || Workers is < 1 or > 2
            || AiScale is not (0 or 2 or 4 or 8) || !Enum.IsDefined(AiModel) || !Enum.IsDefined(Resampling)) throw new ArgumentException("Invalid batch options.");
        new EditRecipe { Steps = Recipe }.Validate();
        Encoding.Validate();
    }
    public IReadOnlyList<ImageEdit> Steps(ImagePixelSize size)
    {
        var steps = Recipe.ToList();
        foreach (var step in steps) size = step.SizeAfter(size);
        if (QuarterTurns != 0)
        {
            var rotation = QuarterTurns == 1 ? ImageEdit.RotateRight : QuarterTurns == 2 ? ImageEdit.Rotate180 : ImageEdit.RotateLeft;
            steps.Add(rotation); size = rotation.SizeAfter(size);
        }
        if (MaximumSide > 0 && (Enlarge || Math.Max(size.Width, size.Height) > MaximumSide))
        {
            var factor = MaximumSide / (double)Math.Max(size.Width, size.Height);
            steps.Add(ImageEdit.Resize(new(Math.Max(1, (int)Math.Round(size.Width * factor)), Math.Max(1, (int)Math.Round(size.Height * factor))), Resampling));
        }
        return steps;
    }
}
