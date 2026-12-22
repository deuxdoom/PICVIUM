using Picvium.Core.Commands;

namespace Picvium.Core.Tests;

public sealed class CommandSearchTests
{
    private static readonly CommandEntry[] Commands =
    [
        new("view.zoomIn", "확대", "보기", "+", true),
        new("view.zoomOut", "축소", "보기", "-", true),
        new("edit.resize", "크기 변경 / 리샘플…", "편집", "Ctrl+R", false),
        new("file.saveAs", "다른 이름으로 저장…", "파일", "Ctrl+S", true),
        new("view.fit", "Fit to Window", "View", "0", true),
        new("view.fullScreen", "Full Screen", "View", "F", true),
        new("edit.flipVertical", "상하 뒤집기", "편집 > 회전 하기", "", true),
    ];

    private static string[] Ids(string? query) => CommandSearch.Find(Commands, query).Select(c => c.Id).ToArray();

    [Fact]
    public void EmptyQueryListsEnabledCommandsFirst()
    {
        var ids = Ids("  ");
        Assert.Equal(Commands.Length, ids.Length);
        Assert.Equal(["view.zoomIn", "edit.flipVertical"], Ids("ㅎㄷ")); // initials from the start rank first
        Assert.Equal("edit.resize", ids[^1]);
    }

    [Theory]
    [InlineData("확대", "view.zoomIn")]
    [InlineData("ㅎㄷ", "view.zoomIn")]
    [InlineData("ㄷㄹㅇㄹㅇㄹ", "file.saveAs")]
    [InlineData("SCREEN", "view.fullScreen")]
    [InlineData("resize", "edit.resize")]
    [InlineData("편집 리샘플", "edit.resize")]
    [InlineData("저장…", "file.saveAs")]
    public void NameInitialsPathAndIdMatch(string query, string expected)
        => Assert.Equal(expected, Ids(query).First());

    [Fact]
    public void NamePrefixRanksBeforeWordStartPathAndId()
    {
        Assert.Equal(["view.fit", "view.fullScreen", "file.saveAs", "edit.flipVertical"], Ids("f")); // name prefixes, then ID matches
        Assert.Equal(["view.fit", "view.fullScreen", "view.zoomOut", "view.zoomIn"], Ids("view")); // path before ID, then by name (축소 < 확대)
        Assert.Empty(Ids("확대 파일"));
        Assert.Empty(Ids(new string('x', 500)));
    }

    [Fact]
    public void NormalizationRemovesAccessKeysAndEllipses()
    {
        Assert.Equal("열기 (o)", CommandSearch.Normalize("열기 (_O)…"));
        Assert.Equal("ㅎㄷ x", CommandSearch.InitialConsonants("확대 x"));
    }
}
