using System.IO.Compression;
using System.Text;
using Picvium.Core.Theming;

namespace Picvium.Core.Tests;

// T-ICON-01: third-party toolbar icon themes are untrusted folders or zip files.
public sealed class IconThemeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-themes-").FullName;
    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><rect width="20" height="20"/></svg>""";

    public void Dispose() => Directory.Delete(_root, true);

    private string Folder(string id, string manifest, params (string Name, string Text)[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, id)).FullName;
        File.WriteAllText(Path.Combine(folder, "theme.json"), manifest);
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(folder, name), text);
        return folder;
    }

    private string Archive(string file, string prefix, params (string Name, byte[] Data)[] entries)
    {
        var path = Path.Combine(_root, file);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var stream = zip.CreateEntry(prefix + name).Open();
            stream.Write(data);
        }
        return path;
    }

    private static string Manifest(string name, string extra = "") => $$"""{ "format": 1, "kind": "icons", "name": "{{name}}"{{extra}} }""";

    [Theory]
    [InlineData(".theme", "")]
    [InlineData(".THEME", "MyTheme/")]
    [InlineData(".zip", "")]
    [InlineData(".pvtheme", "MyTheme/")]
    public void SingleFileThemesReadMappedAndConventionIconsWithoutExtracting(string extension, string prefix)
    {
        var path = Archive("MyTheme" + extension, prefix,
            ("theme.json", Encoding.UTF8.GetBytes(Manifest("My Theme", """, "icons": { "file.open": "open.svg" }"""))),
            ("open.svg", Encoding.UTF8.GetBytes(Svg)), ("view.thumbnails.svg", Encoding.UTF8.GetBytes(Svg)));
        var before = Directory.GetFileSystemEntries(_root).Order().ToArray();
        var theme = Assert.Single(IconThemes.Discover([_root]));
        Assert.Equal("MyTheme", theme.Id); Assert.Equal(path, theme.Location); Assert.True(theme.IsArchive);
        using (var package = IconThemes.Open(theme))
        {
            Assert.Equal(Encoding.UTF8.GetBytes(Svg), package.TryRead("file.open")!.Data);
            Assert.Equal(Encoding.UTF8.GetBytes(Svg), package.TryRead("view.thumbnails")!.Data);
            Assert.Null(package.TryRead("edit.resize"));
        }
        Assert.Equal(before, Directory.GetFileSystemEntries(_root).Order());
        File.Delete(path); // Handles are released, so a creator can replace the theme after it has been read.
    }

    [Fact]
    public void ThemeFileWinsOverSameIdLegacyPackagesAndInvalidFileFallsBack()
    {
        Folder("MyTheme", Manifest("Legacy folder"));
        Archive("MyTheme.zip", "", ("theme.json", Encoding.UTF8.GetBytes(Manifest("Legacy ZIP"))));
        var path = Archive("MyTheme.theme", "", ("theme.json", Encoding.UTF8.GetBytes(Manifest("Single file"))));
        var theme = Assert.Single(IconThemes.Discover([_root]));
        Assert.Equal("Single file", theme.Name); Assert.Equal(path, theme.Location);
        File.WriteAllText(path, "broken ZIP");
        Assert.Equal("Legacy folder", Assert.Single(IconThemes.Discover([_root])).Name);
    }

    [Fact]
    public void FoldersAndArchivesAreFoundWithTheDefaultFirstAndEarlierRootsWinning()
    {
        Folder("default", Manifest("Default", """, "names": { "ko": "기본" }, "author": "Picvium" """));
        Folder("zeta", Manifest("Zeta"));
        Archive("Alpha.zip", "", ("theme.json", Encoding.UTF8.GetBytes(Manifest("Alpha"))), ("file.open.svg", Encoding.UTF8.GetBytes(Svg)));
        Archive("nested.pvtheme", "Nested/", ("theme.json", Encoding.UTF8.GetBytes(Manifest("Nested"))));
        Archive("readme.txt", "", ("theme.json", Encoding.UTF8.GetBytes(Manifest("Ignored"))));
        var second = Directory.CreateTempSubdirectory("picvium-themes-user-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(second, "zeta"));
            File.WriteAllText(Path.Combine(second, "zeta", "theme.json"), Manifest("Shadowed"));
            var themes = IconThemes.Discover([_root, second, Path.Combine(_root, "missing")]);
            Assert.Equal(["default", "Alpha", "nested", "zeta"], themes.Select(t => t.Id));
            Assert.Equal("기본", themes[0].DisplayName("ko"));
            Assert.Equal("Default", themes[0].DisplayName("fr"));
            Assert.Equal("Picvium", themes[0].Author);
            Assert.Equal("Zeta", themes[3].Name); // the first root wins on the same ID
            Assert.True(themes[1].IsArchive);
        }
        finally { Directory.Delete(second, true); }
    }

    [Theory]
    [InlineData("""{ "format": 2, "name": "Future" }""")]
    [InlineData("""{ "format": 1, "kind": "colors", "name": "Other" }""")]
    [InlineData("""{ "format": 1, "kind": 1, "name": "Broken" }""")]
    [InlineData("""{ "format": 1, "kind": true, "name": "Broken" }""")]
    [InlineData("""{ "format": 1, "kind": {}, "name": "Broken" }""")]
    [InlineData("""{ "format": 1, "kind": [], "name": "Broken" }""")]
    [InlineData("""{ "format": 1 }""")]
    [InlineData("""[ 1, 2 ]""")]
    [InlineData("""{ "format": 1, "name": """)]
    public void ThemesWithAnUnusableManifestAreSkipped(string manifest)
    {
        Folder("broken", manifest);
        Folder("good", Manifest("Good"));
        Assert.Equal(["good"], IconThemes.Discover([_root]).Select(t => t.Id));
    }

    [Fact]
    public void IconsComeFromTheMapOrTheCommandIdAndUnsafeNamesAreIgnored()
    {
        Folder("mapped", Manifest("Mapped", """
            , "icons": { "view.zoomIn": "zoom.svg", "view.zoomOut": "../outside.svg", "file.open": "C:evil.svg", "bad key": "x.svg",
                         "view.fit": "fit.png" }
            """), ("zoom.svg", Svg), ("view.zoomOut.svg", Svg), ("file.open.png", "not checked here"), ("edit.crop.svg", Svg));
        var theme = Assert.Single(IconThemes.Discover([_root]));
        using var package = IconThemes.Open(theme);
        Assert.True(package.TryRead("view.zoomIn")!.IsSvg);
        Assert.True(package.TryRead("view.zoomOut")!.IsSvg); // the unsafe mapping is dropped; the convention name is used
        Assert.False(package.TryRead("file.open")!.IsSvg);
        Assert.NotNull(package.TryRead("edit.crop"));
        Assert.Null(package.TryRead("view.fit")); // mapped file is missing: the built-in icon stays
        Assert.Null(package.TryRead("../theme"));
        Assert.Null(package.TryRead("theme"));
    }

    [Theory]
    [InlineData(".theme")]
    [InlineData(".zip")]
    public void ArchiveEntriesOutsideTheThemeAndOversizedOrInflatingFilesAreRejected(string extension)
    {
        Archive("escape" + extension, "", ("theme.json", Encoding.UTF8.GetBytes(Manifest("Escape"))), ("../file.open.svg", Encoding.UTF8.GetBytes(Svg)),
            ("sub/edit.crop.svg", Encoding.UTF8.GetBytes(Svg)));
        var escape = Assert.Single(IconThemes.Discover([_root]));
        using (var package = IconThemes.Open(escape))
        {
            Assert.Null(package.TryRead("file.open"));
            Assert.Null(package.TryRead("edit.crop"));
        }
        File.Delete(escape.Location);
        // A highly compressible 4 MiB entry: over the per-icon limit.
        Archive("bomb" + extension, "", ("theme.json", Encoding.UTF8.GetBytes(Manifest("Bomb"))), ("file.open.svg", new byte[4 << 20]));
        Assert.Empty(IconThemes.Discover([_root]));
        File.Delete(Path.Combine(_root, "bomb" + extension));
        Folder("large", Manifest("Large"), ("file.open.svg", new string(' ', IconThemes.MaxIconBytes + 1)));
        var large = Assert.Single(IconThemes.Discover([_root]));
        using var opened = IconThemes.Open(large);
        Assert.Throws<InvalidDataException>(() => opened.TryRead("file.open"));
    }

    [Theory]
    [InlineData("default", true)]
    [InlineData("My Theme 2.1", true)]
    [InlineData("", false)]
    [InlineData("../up", false)]
    [InlineData("a\\b", false)]
    [InlineData("ends.", false)]
    [InlineData(" lead", false)]
    public void ThemeIdsInSettingsAreBounded(string id, bool valid) => Assert.Equal(valid, IconThemes.IsValidId(id));
}
