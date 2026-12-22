using System.Text.RegularExpressions;

namespace Picvium.IntegrationTests;

/// <summary>
/// TC-PATH: release-facing sources must not contain developer-machine absolute paths
/// (e.g. F:\Picvium, F:\temp\Picvium, C:\Users\...). Dev-only scripts/ and .vscode/ are out of scope.
/// </summary>
public sealed partial class RepositoryPolicyTests
{
    private static readonly string[] ScannedExtensions =
        [".cs", ".c", ".cpp", ".h", ".axaml", ".xaml", ".csproj", ".props", ".targets", ".json", ".manifest", ".resx"];

    private static readonly string[] ScannedRootFiles =
        ["Directory.Build.props", "Directory.Packages.props", "global.json"];

    // A drive letter followed by a path separator, not preceded by a letter/digit (so "https://" does not match).
    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:[\\/]")]
    private static partial Regex AbsoluteDrivePath();

    [Theory]
    [InlineData(@"var root = ""F:\Picvium"";", true)]
    [InlineData(@"<Temp>F:/temp/Picvium</Temp>", true)]
    [InlineData(@"C:\Users\someone\AppData", true)]
    [InlineData(@"xmlns=""https://github.com/avaloniaui""", false)]
    [InlineData(@"d:DesignWidth=""1100""", false)]
    [InlineData(@"Path.Combine(baseDirectory, ""data"")", false)]
    public void Detector_flags_only_absolute_drive_paths(string line, bool expected)
    {
        Assert.Equal(expected, AbsoluteDrivePath().IsMatch(line));
    }

    [Fact]
    public void Release_sources_do_not_hardcode_absolute_drive_paths()
    {
        var repositoryRoot = FindRepositoryRoot();

        var files = Directory.EnumerateFiles(Path.Combine(repositoryRoot, "src"), "*", SearchOption.AllDirectories)
            .Where(file => ScannedExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            .Where(file => !IsBuildOutput(file))
            .Concat(ScannedRootFiles.Select(file => Path.Combine(repositoryRoot, file)).Where(File.Exists));

        var violations =
            (from file in files
             from entry in File.ReadLines(file).Select((text, index) => (Text: text, Number: index + 1))
             where AbsoluteDrivePath().IsMatch(entry.Text)
             select $"{Path.GetRelativePath(repositoryRoot, file)}:{entry.Number}: {entry.Text.Trim()}")
            .ToList();

        Assert.True(violations.Count == 0,
            "Developer absolute paths found in release sources:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    /// <summary>
    /// D-098: the public LGPL bridge copy in licenses/raw/source/ must stay identical to the source that builds
    /// lib/Picvium.Raw.dll; licenses/raw/README.txt points recipients at it.
    /// </summary>
    [Fact]
    public void Public_raw_bridge_source_matches_the_built_bridge()
    {
        var root = FindRepositoryRoot();
        Assert.Equal(File.ReadAllBytes(Path.Combine(root, "src", "Picvium.Imaging.Native", "RawBridge.cpp")),
            File.ReadAllBytes(Path.Combine(root, "licenses", "raw", "source", "RawBridge.cpp")));
    }

    /// <summary>
    /// T1-FMT-D3b: a RID publish builds Picvium.Imaging without a RID, so Windows-only natives and their notices
    /// must sit under the platform condition the app passes in (measured: they leaked into
    /// linux-x64/osx-arm64 packages before).
    /// </summary>
    [Fact]
    public void Windows_only_package_content_is_limited_to_windows_targets()
    {
        var root = FindRepositoryRoot();
        var imaging = System.Xml.Linq.XDocument.Load(Path.Combine(root, "src", "Picvium.Imaging", "Picvium.Imaging.csproj"));
        var windowsOnly = new Regex(@"artifacts/native/|licenses/(raw|gpr|pdfium|zig-runtime|realesrgan)/", RegexOptions.CultureInvariant);
        var content = imaging.Descendants("Content").Where(c => windowsOnly.IsMatch((string?)c.Attribute("Include") ?? "")).ToArray();
        Assert.NotEmpty(content);
        foreach (var item in content)
            Assert.Contains("$(PicviumWindows", (string?)item.Parent!.Attribute("Condition") ?? "");
        var app = File.ReadAllText(Path.Combine(root, "src", "Picvium.App", "Picvium.App.csproj"));
        Assert.Contains("AdditionalProperties=\"PicviumTargetRid=$(RuntimeIdentifier)\"", app);
    }

    private static bool IsBuildOutput(string file)
    {
        var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        return file.Split(separators).Any(segment =>
            segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Picvium.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"Picvium.slnx was not found above '{AppContext.BaseDirectory}'.");
    }
}
