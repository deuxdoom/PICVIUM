using System.Text.Json;
using System.Text.Json.Serialization;
using Picvium.Core.Commands;

namespace Picvium.Core.Settings;

public sealed record PicviumSettings
{
    public const int CurrentVersion = 14;
    public int SchemaVersion { get; init; } = CurrentVersion;
    public DateTimeOffset? LastSavedUtc { get; init; }
    public AppearanceSettings Appearance { get; init; } = new();
    public ViewerSettings Viewer { get; init; } = new();
    public ExportSettings Export { get; init; } = new();
    public MetadataSettings Metadata { get; init; } = new();
    public ToolbarSettings Toolbar { get; init; } = new();
    // A missing action inherits the default binding. An empty string explicitly unbinds it.
    public IReadOnlyDictionary<string, string> Shortcuts { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public WindowSettings Window { get; init; } = new();
    public UpdateSettings Updates { get; init; } = new();
    public HistorySettings History { get; init; } = new();
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record UpdateSettings
{
    public bool CheckOnStartup { get; init; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record AppearanceSettings
{
    public bool ShowToolbar { get; init; } = true;
    public bool ShowStatusBar { get; init; } = true;
    public bool AutoHideMenu { get; init; }
    /// <summary>The folder filmstrip (T2-02); defaults off and is reset off by the viewer at startup.</summary>
    public bool ShowThumbnails { get; init; }
    /// <summary>A supported UI language code, mapped to lang/&lt;LanguageName&gt;.lang; null follows the OS language.</summary>
    public string? Language { get; init; }
    /// <summary>The toolbar icon theme ID (themes/&lt;id&gt;.theme); null is the default theme.</summary>
    public string? IconTheme { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record ViewerSettings
{
    public bool Smooth { get; init; }
    public int Sort { get; init; }
    public bool Descending { get; init; }
    public bool Wrap { get; init; }
    public int Background { get; init; }
    public string BackgroundColor { get; init; } = "#EDEDED";
    public bool Dark { get; init; }
    public int OpeningZoom { get; init; }
    public bool EnlargeSmall { get; init; }
    public int Wheel { get; init; }
    public bool MonitorColor { get; init; }
    public int RawMode { get; init; }
    public bool HideRawJpeg { get; init; }
    public int SlideSeconds { get; init; } = 5;
    public bool SlideRandom { get; init; }
    public bool SlideRepeat { get; init; }
    public bool SlideFullScreen { get; init; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record HistorySettings
{
    public IReadOnlyList<string> Files { get; init; } = [];
    public IReadOnlyList<string> Folders { get; init; } = [];
    public IReadOnlyList<string> Destinations { get; init; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record MetadataSettings
{
    public bool ShowSidebar { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record ToolbarSettings
{
    public IReadOnlyList<string> CommandIds { get; init; } = ToolbarLayout.DefaultIds;
    public bool ShowLabels { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record ExportSettings
{
    public Picvium.Core.Imaging.ImageSaveOptions Options { get; init; } = new();
    public int JpegXlQuality { get; init; } = 90;
    public int JpegQuality { get; init; } = 90;
    public int WebpQuality { get; init; } = 90;
    public int AvifQuality { get; init; } = 80;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record WindowSettings
{
    public WindowBounds? NormalBounds { get; init; }
    public bool Maximized { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Screen position is in physical pixels; client dimensions are in device-independent units.</summary>
public sealed record WindowBounds
{
    public int X { get; init; }
    public int Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public double Scaling { get; init; } = 1;
    public int ScreenX { get; init; }
    public int ScreenY { get; init; }
    public int ScreenWidth { get; init; }
    public int ScreenHeight { get; init; }
    public string? ScreenName { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public interface IRuntimePaths
{
    bool IsPortable { get; }
    string SettingsDirectory { get; }
    string CacheDirectory { get; }
    string LogsDirectory { get; }
    void EnsureSettingsDirectory() => Directory.CreateDirectory(SettingsDirectory);
}

public sealed record SettingsIssue(string Key, string Reason);
public enum SettingsLoadState { Missing, Loaded, Migrated, RecoveredBackup, DefaultsAfterCorruption, FutureVersion, Unavailable }
public sealed record SettingsLoadResult(PicviumSettings Settings, SettingsLoadState State, bool CanSave,
    IReadOnlyList<SettingsIssue> Issues);
