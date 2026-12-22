namespace Picvium.Core.Batch;

public enum BatchReason
{
    None, SourceCollision, DuplicateTarget, TargetExists,
    UnsupportedFormat, TooLarge, Blocked, Corrupt, AccessDenied, IoError,
}

public sealed record BatchItem(string Source, string Target, BatchReason SkipReason);

/// <summary>A bounded, immutable file/name plan. No disk reads: existence is checked by the worker.</summary>
public sealed class BatchPlan
{
    public const int MaximumFiles = 10_000;
    private BatchPlan(string outputFolder, string extension, BatchItem[] items)
    {
        OutputFolder = outputFolder;
        Extension = extension;
        Items = Array.AsReadOnly(items);
    }

    public string OutputFolder { get; }
    public string Extension { get; }
    public IReadOnlyList<BatchItem> Items { get; }
    public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static BatchPlan Create(IEnumerable<string> sources, string outputFolder, string extension,
        string prefix = "", string suffix = "", bool number = false, BatchNaming? naming = null,
        IReadOnlyDictionary<string, BatchNameData>? nameData = null, string? sourceRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        if (extension is not ("jpg" or "png" or "bmp" or "tif" or "webp" or "avif" or "gif" or "jxl"))
            throw new ArgumentException("Unsupported output extension.", nameof(extension));
        ValidatePart(prefix);
        ValidatePart(suffix);
        outputFolder = Path.GetFullPath(outputFolder);
        var paths = sources.Select(Path.GetFullPath).Distinct(PathComparer).Take(MaximumFiles + 1).ToArray();
        if (paths.Length is 0 or > MaximumFiles)
            throw new ArgumentException($"Select 1–{MaximumFiles} files.", nameof(sources));
        var inputs = new HashSet<string>(paths, PathComparer);
        var outputs = new HashSet<string>(PathComparer);
        var items = new BatchItem[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            var stem = prefix + (naming?.Expand(paths[i], i + 1, nameData?.GetValueOrDefault(paths[i])) ?? Path.GetFileNameWithoutExtension(paths[i]))
                + suffix + (number ? $"_{i + 1:D4}" : "");
            ValidatePart(stem);
            var firstPart = stem.Split('.')[0].ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(stem) || stem.EndsWith('.') || stem.EndsWith(' ') || stem.Length + extension.Length + 1 > 240
                || firstPart is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || firstPart.Length == 4 && (firstPart.StartsWith("COM") || firstPart.StartsWith("LPT")) && "123456789¹²³".Contains(firstPart[3]))
                throw new ArgumentException("Invalid output file name.");
            var relative = sourceRoot is null ? "" : Path.GetRelativePath(Path.GetFullPath(sourceRoot), Path.GetDirectoryName(paths[i])!);
            if (relative == ".") relative = "";
            if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(".."))
                throw new ArgumentException("A source is outside the selected root folder.");
            var target = Path.Combine(outputFolder, relative, stem + "." + extension);
            var reason = inputs.Contains(target) ? BatchReason.SourceCollision
                : !outputs.Add(target) ? BatchReason.DuplicateTarget : BatchReason.None;
            items[i] = new BatchItem(paths[i], target, reason);
        }
        return new BatchPlan(outputFolder, extension, items);
    }

    private static void ValidatePart(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // Portable file names: also reject Windows separators, ADS syntax and reserved punctuation on Unix.
        if (value.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
            throw new ArgumentException("File names cannot contain separators, reserved punctuation or control characters.");
    }
}
