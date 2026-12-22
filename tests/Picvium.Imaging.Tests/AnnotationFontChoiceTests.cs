using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

// The bundled SUIT has no accented Latin, Cyrillic, kana or Han characters; those texts need an operating system font.
public sealed class AnnotationFontChoiceTests
{
    private static string Bundled => Path.Combine(AppContext.BaseDirectory, "fonts", "SUIT-Regular.otf");
    private static string Windows(string file) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);

    [Fact]
    public void CoverageMatchesTheCharacterCountOfTheBundledFont()
    {
        // Counted separately from the official 2.0.5 file.
        Assert.Equal(11437, Enumerable.Range(0x20, 0xD800 - 0x20).Concat(Enumerable.Range(0xE000, 0x2000 - 2))
            .Count(c => FontCoverage.Missing(Bundled, ((char)c).ToString()) == 0));
        Assert.Equal(0, FontCoverage.Missing(Bundled, "Picvium 사진 힣 © ‘2026’…"));
        Assert.Equal(4, FontCoverage.Missing(Bundled, "é Ф あ 写"));
        Assert.Equal(1, FontCoverage.Missing(Bundled, "\U0001F600")); // one character outside the first plane
    }

    [Fact]
    public void UnreadableFontsCoverNothing()
    {
        var root = Directory.CreateTempSubdirectory("picvium-font-coverage-").FullName;
        try
        {
            Assert.Equal(2, FontCoverage.Missing(Path.Combine(root, "missing.ttf"), "ab"));
            var whole = File.ReadAllBytes(Bundled);
            foreach (var length in new[] { 0, 3, 40, 200, 5000 })
            {
                var path = Path.Combine(root, length + ".otf");
                File.WriteAllBytes(path, whole[..length]);
                Assert.Equal(2, FontCoverage.Missing(path, "ab"));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(AnnotationFont.Korean, "사진 Picvium", null)]
    [InlineData(AnnotationFont.Latin, "© Picvium", null)]
    [InlineData(AnnotationFont.Latin, "café", "segoeui.ttf")]
    [InlineData(AnnotationFont.Latin, "Привет", "segoeui.ttf")]
    [InlineData(AnnotationFont.Korean, "사진 café", "malgun.ttf")]
    [InlineData(AnnotationFont.Japanese, "写真です", "YuGothR.ttc")]
    [InlineData(AnnotationFont.SimplifiedChinese, "图像", "msyh.ttc")]
    [InlineData(AnnotationFont.TraditionalChinese, "圖像", "msjh.ttc")]
    [InlineData(AnnotationFont.Korean, "图像です", null)] // checked for coverage only: no Korean font has both
    public void TheFirstFontWithEveryCharacterIsUsed(AnnotationFont font, string text, string? system)
    {
        if (!OperatingSystem.IsWindows()) return;
        var chosen = AnnotationFonts.Choose(font, text, TestContext.Current.CancellationToken);
        Assert.Equal(0, FontCoverage.Missing(chosen, text));
        if (system is not null) Assert.Equal(Windows(system), chosen, ignoreCase: true);
        else if (FontCoverage.Missing(Bundled, text) == 0) Assert.Equal(Bundled, chosen);
    }

    [Fact]
    public void TextNoFontCoversStillGetsAFont()
        => Assert.True(File.Exists(AnnotationFonts.Choose(AnnotationFont.Korean, "\U0010FFFD\U0010FFFC", TestContext.Current.CancellationToken)));
}
