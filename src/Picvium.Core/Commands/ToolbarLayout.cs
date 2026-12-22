namespace Picvium.Core.Commands;

/// <summary>Stable toolbar layout IDs; separators are layout tokens, never executable actions.</summary>
public static class ToolbarLayout
{
    public const string Separator = "separator";
    public const int MaximumItems = 64;
    public static IReadOnlyList<string> DefaultIds { get; } = Array.AsReadOnly(new[]
    {
        "file.open", "file.saveAs", Separator, "nav.prev", "nav.next", Separator,
        "view.zoomIn", "view.zoomOut", "view.fit", "view.actualSize", "view.smooth", Separator,
        "edit.rotateCcw", "edit.rotateCw", Separator,
        "view.fullScreen", "panel.metadata", "view.thumbnails",
    });

    /// <summary>The unchanged settings v8–v9 default, used only to migrate an uncustomized toolbar.</summary>
    public static IReadOnlyList<string> DefaultIdsV8 { get; } = Array.AsReadOnly(new[]
    {
        "file.open", "file.saveAs", Separator, "nav.prev", "nav.next", Separator,
        "view.zoomIn", "view.zoomOut", "view.fit", "view.actualSize", "view.smooth", Separator,
        "edit.rotateCcw", "edit.resize", "edit.crop", "edit.rotateCw", "ai.upscale", Separator,
        "view.fullScreen", "panel.metadata", "view.playPause", "view.previousPage", "view.nextPage",
    });

    /// <summary>
    /// The default of settings v3–v7, before <c>ai.upscale</c> (T5A-03). A saved toolbar that is still exactly this list was
    /// never customized and moves to <see cref="DefaultIdsV8"/> (settings v8); a customized one is left as it is.
    /// </summary>
    public static IReadOnlyList<string> DefaultIdsV7 { get; } = Array.AsReadOnly(new[]
    {
        "file.open", "file.saveAs", Separator, "nav.prev", "nav.next", Separator,
        "view.zoomIn", "view.zoomOut", "view.fit", "view.actualSize", "view.smooth", Separator,
        "edit.rotateCcw", "edit.resize", "edit.crop", "edit.rotateCw", Separator,
        "view.fullScreen", "panel.metadata", "view.playPause", "view.previousPage", "view.nextPage",
    });

    public static bool IsValidId(string? id)
    {
        if (id == Separator) return true;
        if (string.IsNullOrEmpty(id) || id.Length > 128) return false;
        var segments = id.Split('.');
        return segments.Length >= 2 && segments.All(s => s.Length > 0 && s[0] is >= 'a' and <= 'z' && s.All(char.IsAsciiLetterOrDigit));
    }

    /// <summary>Ignores unknown/unavailable actions and redundant separators without modifying saved IDs.</summary>
    public static IReadOnlyList<string> Resolve(IEnumerable<string> ids, IEnumerable<string> availableIds)
    {
        var available = availableIds.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var id in ids.Take(MaximumItems))
        {
            if (id == Separator)
            {
                if (result.Count > 0 && result[^1] != Separator) result.Add(id);
            }
            else if (available.Contains(id) && seen.Add(id)) result.Add(id);
        }
        if (result.Count > 0 && result[^1] == Separator) result.RemoveAt(result.Count - 1);
        return result.AsReadOnly();
    }
}
