using System.Text.Json;
using Picvium.Core.Settings;
using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class WindowPlacementTests : IDisposable
{
    private static readonly ScreenArea Primary = new(0, 0, 2560, 1400, 1.5, true, @"\\.\DISPLAY1");
    private static readonly ScreenArea Left = new(-1920, 120, 1920, 1040, 1.0, false, @"\\.\DISPLAY2");

    private static WindowBounds Saved(int x, int y, double width, double height, ScreenArea screen) => new()
    {
        X = x, Y = y, Width = width, Height = height, Scaling = screen.Scaling,
        ScreenX = screen.X, ScreenY = screen.Y, ScreenWidth = screen.Width, ScreenHeight = screen.Height, ScreenName = screen.Name,
    };

    [Fact]
    public void SameDisplayRestoresTheExactPositionAndSize()
    {
        var saved = Saved(300, 200, 1100, 720, Primary);
        var restored = WindowPlacement.Restore(saved, [Primary, Left])!;
        Assert.Equal((300, 200, 1100d, 720d, 1.5), (restored.X, restored.Y, restored.Width, restored.Height, restored.Scaling));
        Assert.Equal(Primary.Name, restored.ScreenName);
    }

    [Fact]
    public void NegativeCoordinatesOnASecondaryDisplayAreKept()
    {
        var restored = WindowPlacement.Restore(Saved(-1700, 300, 900, 600, Left), [Primary, Left])!;
        Assert.Equal((-1700, 300, 900d, 600d), (restored.X, restored.Y, restored.Width, restored.Height));
        Assert.Equal(Left.Name, restored.ScreenName);
    }

    [Fact]
    public void DisconnectedDisplayCentresTheWindowOnThePrimaryWorkArea()
    {
        var restored = WindowPlacement.Restore(Saved(-1700, 300, 900, 600, Left), [Primary])!;
        Assert.Equal(Primary.Name, restored.ScreenName);
        var pixelWidth = (int)Math.Ceiling((900 + 16) * 1.5);
        var pixelHeight = (int)Math.Ceiling((600 + 40) * 1.5);
        Assert.Equal((int)Math.Round((2560 - pixelWidth) / 2.0), restored.X);
        Assert.Equal((int)Math.Round((1400 - pixelHeight) / 2.0), restored.Y);
        Assert.Equal(1.5, restored.Scaling);
    }

    [Fact]
    public void ScalingChangeKeepsTheDipOffsetFromTheWorkArea()
    {
        var before = Primary with { Scaling = 1.0 };
        var restored = WindowPlacement.Restore(Saved(200, 100, 1000, 700, before), [Primary])!;
        Assert.Equal((300, 150), (restored.X, restored.Y));
        Assert.Equal(1000, restored.Width);
    }

    [Fact]
    public void OffscreenAndOversizedGeometryIsPulledInsideTheWorkArea()
    {
        var shrunk = Primary with { Width = 1280, Height = 720, Scaling = 1.0 };
        var restored = WindowPlacement.Restore(Saved(2000, 1200, 2400, 1300, Primary), [shrunk])!;
        Assert.Equal(1280 - 16, restored.Width);
        Assert.Equal(720 - 40, restored.Height);
        Assert.InRange(restored.X, 0, 1280 - (int)Math.Ceiling(restored.Width + 16));
        Assert.InRange(restored.Y, 0, 720 - (int)Math.Ceiling(restored.Height + 40));
    }

    [Fact]
    public void TinyWorkAreaKeepsAPositiveMinimumSize()
    {
        var tiny = new ScreenArea(0, 0, 100, 90, 1.0, true, "tiny");
        var restored = WindowPlacement.Restore(Saved(10, 10, 900, 700, tiny), [tiny])!;
        Assert.Equal(84, restored.Width);
        Assert.Equal(64, restored.Height);
        Assert.Equal((0, 0), (restored.X, restored.Y));
    }

    [Theory]
    [InlineData(double.NaN, 700, 1.0)]
    [InlineData(20, 700, 1.0)]
    [InlineData(900, 700, 0)]
    [InlineData(900, 99999, 1.0)]
    public void InvalidGeometryIsRejected(double width, double height, double scaling)
    {
        var saved = Saved(10, 10, width, height, Primary) with { Scaling = scaling };
        Assert.False(WindowPlacement.IsValid(saved));
        Assert.Null(WindowPlacement.Restore(saved, [Primary]));
    }

    [Fact]
    public void NoReportedDisplayLeavesPlacementToTheWindowManager()
        => Assert.Null(WindowPlacement.Restore(Saved(10, 10, 900, 700, Primary), []));

    // Settings schema 4 (window category).
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-window-").FullName;
    private sealed record Paths(string SettingsDirectory) : IRuntimePaths
    {
        public bool IsPortable => true;
        public string CacheDirectory => Path.Combine(SettingsDirectory, "cache");
        public string LogsDirectory => Path.Combine(SettingsDirectory, "logs");
    }
    private string FilePath => Path.Combine(_folder, "settings.ini");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task V3MigrationAddsOnlyTheWindowDefaultsWithoutSidecars()
    {
        const string original = """{"schemaVersion":3,"viewer":{"smooth":true},"toolbar":{"commandIds":["file.open"],"showLabels":true},"future":1}""";
        await File.WriteAllTextAsync(FilePath, original, Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Migrated, result.State);
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        Assert.Null(result.Settings.Window.NormalBounds);
        Assert.False(result.Settings.Window.Maximized);
        Assert.True(result.Settings.Viewer.Smooth);
        Assert.Equal(["file.open"], result.Settings.Toolbar.CommandIds);
        Assert.DoesNotContain(result.Issues, i => i.Key.StartsWith("window", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WindowGeometryAndUnknownNestedFieldsRoundTrip()
    {
        await File.WriteAllTextAsync(FilePath, """
            {"schemaVersion":SCHEMA,"window":{"maximized":true,"snap":"left","normalBounds":{"x":-1700,"y":300,"width":900.5,"height":600,"scaling":1.25,
             "screenX":-1920,"screenY":0,"screenWidth":1920,"screenHeight":1040,"screenName":"\\\\.\\DISPLAY2","monitorId":{"edid":"ABC"}}}}
            """.Replace("SCHEMA", PicviumSettings.CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)), Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Equal(SettingsLoadState.Loaded, result.State);
        var bounds = result.Settings.Window.NormalBounds!;
        Assert.Equal((-1700, 300, 900.5, 1.25, @"\\.\DISPLAY2"), (bounds.X, bounds.Y, bounds.Width, bounds.Scaling, bounds.ScreenName));
        Assert.True(result.Settings.Window.Maximized);
        await store.SaveAsync(result.Settings with { Window = result.Settings.Window with { Maximized = false } }, Token);
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(FilePath, Token));
        var window = json.RootElement.GetProperty("window");
        Assert.Equal("left", window.GetProperty("snap").GetString());
        Assert.Equal("ABC", window.GetProperty("normalBounds").GetProperty("monitorId").GetProperty("edid").GetString());
        Assert.False(window.GetProperty("maximized").GetBoolean());
    }

    [Theory]
    [InlineData("""{"x":1,"y":1,"width":-5,"height":600,"scaling":1,"screenX":0,"screenY":0,"screenWidth":1920,"screenHeight":1040}""")]
    [InlineData("""{"x":1,"y":1,"width":900,"height":600,"scaling":1,"screenX":0,"screenY":0,"screenWidth":1920}""")]
    [InlineData("""{"x":"left","y":1,"width":900,"height":600,"scaling":1,"screenX":0,"screenY":0,"screenWidth":1920,"screenHeight":1040}""")]
    [InlineData("\"bounds\"")]
    public async Task InvalidBoundsFallBackAloneWithoutLosingTheMaximizedFlag(string bounds)
    {
        await File.WriteAllTextAsync(FilePath, """{"schemaVersion":4,"viewer":{"smooth":true},"window":{"maximized":true,"normalBounds":""" + bounds + "}}", Token);
        using var store = new SettingsStore(new Paths(_folder));
        var result = await store.LoadAsync(Token);
        Assert.Null(result.Settings.Window.NormalBounds);
        Assert.True(result.Settings.Window.Maximized);
        Assert.True(result.Settings.Viewer.Smooth);
        Assert.Contains(result.Issues, i => i.Key == "window.normalBounds");
    }
}
