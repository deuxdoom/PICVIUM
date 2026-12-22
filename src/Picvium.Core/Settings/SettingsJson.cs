using System.Text.Json;
using System.Text.Json.Nodes;
using Picvium.Core.Commands;

namespace Picvium.Core.Settings;

internal static class SettingsJson
{
    internal const int MaximumBytes = 1 << 20;
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 32 };

    internal static byte[] Serialize(PicviumSettings value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    internal static (JsonObject Root, int Version) Parse(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes) throw new JsonException("Settings exceed the one MiB limit.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        UniqueKeys(document.RootElement);
        if (JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }) is not JsonObject root)
            throw new JsonException("Settings root must be an object.");
        var version = 0; // unversioned category prototype; migrate explicitly to the initial v1 schema
        if (root["schemaVersion"] is { } node && (node is not JsonValue v || !v.TryGetValue(out version) || version < 0))
            throw new JsonException("Invalid schema version.");
        return (root, version);
    }

    internal static JsonObject Migrate(JsonObject root, int version)
    {
        while (version < PicviumSettings.CurrentVersion)
        {
            root = version switch
            {
                0 => MigrateV0(root),
                1 => MigrateV1(root),
                2 => MigrateV2(root),
                3 => MigrateV3(root),
                4 => MigrateV4(root),
                5 => MigrateV5(root),
                6 => MigrateV6(root),
                7 => MigrateV7(root),
                8 => MigrateV8(root),
                9 => MigrateV9(root),
                10 => MigrateV10(root),
                11 => MigrateV11(root),
                12 => MigrateV12(root),
                13 => MigrateV13(root),
                _ => throw new JsonException($"No settings migration from v{version}."),
            };
            version++;
        }
        return root;
    }

    private static JsonObject MigrateV0(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 1;
        return copy;
    }

    private static JsonObject MigrateV1(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 2;
        // Preserve unknown metadata fields from a prototype; supply only the new category's default.
        if (!copy.ContainsKey("metadata")) copy["metadata"] = new JsonObject { ["showSidebar"] = false };
        return copy;
    }

    private static JsonObject MigrateV2(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 3;
        if (!copy.ContainsKey("toolbar")) copy["toolbar"] = new JsonObject { ["commandIds"] = JsonSerializer.SerializeToNode(ToolbarLayout.DefaultIds), ["showLabels"] = false };
        return copy;
    }

    internal static PicviumSettings Normalize(JsonObject root, List<SettingsIssue> issues)
    {
        JsonObject Category(string key)
        {
            if (root[key] is JsonObject obj) return obj;
            if (root.ContainsKey(key)) issues.Add(new(key, "Invalid category; defaults used."));
            return new();
        }
        bool Bool(JsonObject category, string key, bool fallback, string prefix)
        {
            if (!category.ContainsKey(key)) return fallback;
            if (category[key] is JsonValue v && v.TryGetValue<bool>(out var value)) return value;
            issues.Add(new(prefix + "." + key, "Invalid boolean; default used."));
            return fallback;
        }
        int Quality(JsonObject category, string key, int fallback)
        {
            if (!category.ContainsKey(key)) return fallback;
            if (category[key] is JsonValue v && v.TryGetValue<int>(out var value) && value is >= 1 and <= 100) return value;
            issues.Add(new("export." + key, "Quality must be 1..100; default used."));
            return fallback;
        }
        int Number(string key, int fallback, int max, int min = 0)
        {
            var category = Category("viewer");
            if (!category.ContainsKey(key)) return fallback;
            if (category[key] is JsonValue v && v.TryGetValue<int>(out var number) && number >= min && number <= max) return number;
            issues.Add(new("viewer." + key, "Invalid range; default used.")); return fallback;
        }
        IReadOnlyList<string> Paths(JsonObject category, string key)
        {
            if (category[key] is not JsonArray paths) return [];
            return paths.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var path) ? path : null)
                .Where(p => !string.IsNullOrWhiteSpace(p) && p.Length <= 32768 && !p.Contains('\0'))
                .Cast<string>().Distinct(StringComparer.Ordinal).Take(12).ToArray();
        }
        var appearance = Category("appearance"); var viewer = Category("viewer"); var export = Category("export"); var metadata = Category("metadata"); var toolbar = Category("toolbar"); var window = Category("window"); var updates = Category("updates"); var history = Category("history");
        var color = viewer["backgroundColor"] is JsonValue cv && cv.TryGetValue<string>(out var hex) && hex.Length == 7 && hex[0] == '#'
            && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out _) ? hex : "#EDEDED";
        DateTimeOffset? saved = null;
        if (root["lastSavedUtc"] is JsonValue time && time.TryGetValue<DateTimeOffset>(out var value)) saved = value;
        else if (root["lastSavedUtc"] is not null) issues.Add(new("lastSavedUtc", "Invalid time; ignored."));
        return new()
        {
            LastSavedUtc = saved,
            Appearance = new() { ShowToolbar = Bool(appearance, "showToolbar", true, "appearance"), ShowStatusBar = Bool(appearance, "showStatusBar", true, "appearance"),
                AutoHideMenu = Bool(appearance, "autoHideMenu", false, "appearance"),
                ShowThumbnails = Bool(appearance, "showThumbnails", false, "appearance"),
                Language = Language(appearance, issues), IconTheme = IconTheme(appearance, issues),
                Extra = Extra(appearance, issues, "appearance", "showToolbar", "showStatusBar", "autoHideMenu", "showThumbnails", "language", "iconTheme") },
            Viewer = new() { Smooth = Bool(viewer, "smooth", false, "viewer"), Sort = Number("sort", 0, 5),
                Descending = Bool(viewer, "descending", false, "viewer"), Wrap = Bool(viewer, "wrap", false, "viewer"),
                Background = Number("background", 0, 1), BackgroundColor = color, Dark = Bool(viewer, "dark", false, "viewer"),
                OpeningZoom = Number("openingZoom", 0, 4), EnlargeSmall = Bool(viewer, "enlargeSmall", false, "viewer"), Wheel = Number("wheel", 0, 2),
                MonitorColor = Bool(viewer, "monitorColor", false, "viewer"), RawMode = Number("rawMode", 0, 2), HideRawJpeg = Bool(viewer, "hideRawJpeg", false, "viewer"),
                SlideSeconds = Number("slideSeconds", 5, 3600, 1), SlideRandom = Bool(viewer, "slideRandom", false, "viewer"),
                SlideRepeat = Bool(viewer, "slideRepeat", false, "viewer"), SlideFullScreen = Bool(viewer, "slideFullScreen", true, "viewer"),
                Extra = Extra(viewer, issues, "viewer", "smooth", "sort", "descending", "wrap", "background", "backgroundColor", "dark", "openingZoom", "enlargeSmall", "wheel", "monitorColor", "rawMode", "hideRawJpeg", "slideSeconds", "slideRandom", "slideRepeat", "slideFullScreen") },
            History = new() { Files = Paths(history, "files"), Folders = Paths(history, "folders"), Destinations = Paths(history, "destinations"),
                Extra = Extra(history, issues, "history", "files", "folders", "destinations") },
            Export = new() { JpegQuality = Quality(export, "jpegQuality", 90), WebpQuality = Quality(export, "webpQuality", 90), AvifQuality = Quality(export, "avifQuality", 80),
                JpegXlQuality = Quality(export, "jpegXlQuality", 90), Options = SaveOptions(export, issues),
                Extra = Extra(export, issues, "export", "jpegQuality", "webpQuality", "avifQuality", "jpegXlQuality", "options") },
            Metadata = new() { ShowSidebar = Bool(metadata, "showSidebar", false, "metadata"), Extra = Extra(metadata, issues, "metadata", "showSidebar") },
            Toolbar = new() { CommandIds = ToolbarIds(toolbar, issues), ShowLabels = Bool(toolbar, "showLabels", false, "toolbar"), Extra = Extra(toolbar, issues, "toolbar", "commandIds", "showLabels") },
            Window = new() { NormalBounds = NormalBounds(window, issues), Maximized = Bool(window, "maximized", false, "window"), Extra = Extra(window, issues, "window", "normalBounds", "maximized") },
            Updates = new() { CheckOnStartup = Bool(updates, "checkOnStartup", true, "updates"), Extra = Extra(updates, issues, "updates", "checkOnStartup") },
            Shortcuts = ShortcutOverrides(Category("shortcuts"), issues),
            Extra = Extra(root, issues, "", "schemaVersion", "lastSavedUtc", "appearance", "viewer", "export", "metadata", "toolbar", "window", "updates", "history", "shortcuts"),
        };
    }

    private static JsonObject MigrateV3(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 4;
        if (!copy.ContainsKey("window")) copy["window"] = new JsonObject { ["normalBounds"] = null, ["maximized"] = false };
        return copy;
    }

    // v5 adds appearance.language; an absent value keeps following the OS language, so no field is written.
    private static JsonObject MigrateV4(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 5;
        return copy;
    }

    // v6 adds appearance.showThumbnails (default off; absent means off).
    private static JsonObject MigrateV5(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 6;
        return copy;
    }

    // v7 adds appearance.iconTheme (absent or null means the default theme).
    private static JsonObject MigrateV6(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 7;
        return copy;
    }

    // v8 adds ai.upscale to the default toolbar (T5A-03): a toolbar still exactly at the v7 default gets the new default.
    private static JsonObject MigrateV7(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 8;
        if (copy["toolbar"] is JsonObject toolbar && toolbar["commandIds"] is JsonArray ids
            && ids.Select(n => n is JsonValue v && v.TryGetValue<string>(out var id) ? id : null).SequenceEqual(ToolbarLayout.DefaultIdsV7))
            toolbar["commandIds"] = JsonSerializer.SerializeToNode(ToolbarLayout.DefaultIdsV8);
        return copy;
    }

    private static JsonObject MigrateV8(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 9;
        if (!copy.ContainsKey("updates")) copy["updates"] = new JsonObject { ["checkOnStartup"] = true };
        return copy;
    }

    // v10 changes only an unchanged v8/v9 default. Custom toolbar choices and all other preferences survive.
    private static JsonObject MigrateV9(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 10;
        if (copy["toolbar"] is JsonObject toolbar && toolbar["commandIds"] is JsonArray ids
            && ids.Select(n => n is JsonValue v && v.TryGetValue<string>(out var id) ? id : null).SequenceEqual(ToolbarLayout.DefaultIdsV8))
            toolbar["commandIds"] = JsonSerializer.SerializeToNode(ToolbarLayout.DefaultIds);
        return copy;
    }

    private static JsonObject MigrateV10(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 11;
        return copy;
    }

    private static JsonObject MigrateV11(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone(); copy["schemaVersion"] = 12; return copy;
    }
    private static JsonObject MigrateV12(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone(); copy["schemaVersion"] = 13; return copy;
    }

    private static JsonObject MigrateV13(JsonObject root)
    {
        var copy = (JsonObject)root.DeepClone();
        copy["schemaVersion"] = 14;
        return copy;
    }

    internal const int MaximumShortcuts = 512;
    internal static bool ValidShortcut(string id, string? keys) =>
        id != ToolbarLayout.Separator && ToolbarLayout.IsValidId(id) && keys is { Length: <= 64 }
        && (keys.Length == 0 || !string.IsNullOrWhiteSpace(keys)) && !keys.Any(char.IsControl);

    private static Dictionary<string, string> ShortcutOverrides(JsonObject entries, List<SettingsIssue> issues)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (entries.Count > MaximumShortcuts)
        {
            issues.Add(new("shortcuts", "Too many keyboard shortcuts; defaults used."));
            return result;
        }
        foreach (var (id, entry) in entries)
        {
            if (entry is JsonValue value && value.TryGetValue<string>(out var keys) && ValidShortcut(id, keys))
                result.Add(id, keys);
            else issues.Add(new("shortcuts." + id, "Invalid shortcut; default used."));
        }
        return result;
    }

    private static Picvium.Core.Imaging.ImageSaveOptions SaveOptions(JsonObject export, List<SettingsIssue> issues)
    {
        var root = export["options"] as JsonObject ?? new();
        bool Flag(string key, bool fallback)
        {
            if (!root.ContainsKey(key)) return fallback;
            if (root[key] is JsonValue value && value.TryGetValue<bool>(out var flag)) return flag;
            issues.Add(new("export.options." + key, "Invalid boolean; default used.")); return fallback;
        }
        int Number(string key, int fallback, int max)
        {
            if (!root.ContainsKey(key)) return fallback;
            if (root[key] is JsonValue value && value.TryGetValue<int>(out var number) && number >= 0 && number <= max) return number;
            issues.Add(new("export.options." + key, "Invalid range; default used.")); return fallback;
        }
        return new() { PreserveMetadata = Flag("preserveMetadata", true), JpegProgressive = Flag("jpegProgressive", false),
            PreserveAnimation = Flag("preserveAnimation", false), JpegSubsampling = Number("jpegSubsampling", 0, 3), PngCompression = Number("pngCompression", 6, 9),
            Extra = Extra(root, issues, "export.options", "preserveMetadata", "jpegProgressive", "preserveAnimation", "jpegSubsampling", "pngCompression") };
    }

    private static string? IconTheme(JsonObject appearance, List<SettingsIssue> issues)
    {
        if (!appearance.ContainsKey("iconTheme") || appearance["iconTheme"] is null) return null;
        if (appearance["iconTheme"] is JsonValue v && v.TryGetValue<string>(out var id) && Theming.IconThemes.IsValidId(id)) return id;
        issues.Add(new("appearance.iconTheme", "Invalid icon theme; the default theme is used."));
        return null;
    }

    private static string? Language(JsonObject appearance, List<SettingsIssue> issues)
    {
        if (!appearance.ContainsKey("language") || appearance["language"] is null) return null;
        if (appearance["language"] is JsonValue v && v.TryGetValue<string>(out var code) && Localization.Languages.IsSupported(code)) return code;
        issues.Add(new("appearance.language", "Unsupported language; the OS language is used."));
        return null;
    }

    private static WindowBounds? NormalBounds(JsonObject window, List<SettingsIssue> issues)
    {
        if (window["normalBounds"] is null) return null;
        try
        {
            if (window["normalBounds"] is JsonObject obj && obj.ContainsKey("x") && obj.ContainsKey("y")
                && obj.ContainsKey("width") && obj.ContainsKey("height") && obj.ContainsKey("scaling")
                && obj.ContainsKey("screenX") && obj.ContainsKey("screenY") && obj.ContainsKey("screenWidth") && obj.ContainsKey("screenHeight")
                && obj.Deserialize<WindowBounds>(Options) is { } bounds && Viewing.WindowPlacement.IsValid(bounds))
                return bounds;
        }
        catch (JsonException) { }
        issues.Add(new("window.normalBounds", "Invalid window geometry; default location used."));
        return null;
    }

    private static IReadOnlyList<string> ToolbarIds(JsonObject category, List<SettingsIssue> issues)
    {
        if (!category.ContainsKey("commandIds")) return ToolbarLayout.DefaultIds;
        if (category["commandIds"] is not JsonArray items || items.Count > ToolbarLayout.MaximumItems)
        {
            issues.Add(new("toolbar.commandIds", "Invalid list or more than 64 items; defaults used."));
            return ToolbarLayout.DefaultIds;
        }
        var ids = new List<string>(); var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var id) || !ToolbarLayout.IsValidId(id))
                issues.Add(new("toolbar.commandIds", "Invalid command ID ignored."));
            else if (id == ToolbarLayout.Separator || seen.Add(id)) ids.Add(id);
            else issues.Add(new("toolbar.commandIds", "Duplicate command ID ignored."));
        }
        return ids.AsReadOnly();
    }

    private static Dictionary<string, JsonElement>? Extra(JsonObject root, List<SettingsIssue> issues, string prefix, params string[] known)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, node) in root)
        {
            if (known.Contains(key, StringComparer.Ordinal)) continue;
            issues.Add(new(prefix.Length == 0 ? key : prefix + "." + key, "Unknown field preserved."));
            result.Add(key, JsonSerializer.SerializeToElement(node, Options));
        }
        return result.Count > 0 ? result : null;
    }

    private static void UniqueKeys(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in node.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new JsonException("Duplicate settings key: " + property.Name);
                UniqueKeys(property.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var child in node.EnumerateArray()) UniqueKeys(child);
    }
}
