using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class NaturalFileNameComparerTests
{
    [Fact]
    public void DigitRunsCompareByValueAndLettersIgnoreCase()
    {
        string[] names = ["img10.jpg", "IMG2.jpg", "img1.jpg", "img02b.jpg", "a.png", "img002.jpg", "B.png", "img.jpg",
            "사진 3.jpg", "사진 20.jpg", "가.png"];
        var sorted = names.Order(NaturalFileNameComparer.Instance).ToArray();
        Assert.Equal(["a.png", "B.png", "img.jpg", "img1.jpg", "IMG2.jpg", "img002.jpg", "img02b.jpg", "img10.jpg",
            "가.png", "사진 3.jpg", "사진 20.jpg"], sorted);
    }

    [Theory]
    [InlineData("x9", "x10", -1)]
    [InlineData("x10", "x9", 1)]
    [InlineData("x0", "x00", -1)]  // same value: ordinal tie-break keeps the order total
    [InlineData("Photo", "photo", -1)]
    [InlineData("a", "a", 0)]
    [InlineData("a", "ab", -1)]
    [InlineData("99999999999999999999999", "100000000000000000000000", -1)] // longer than any integer type
    public void CompareIsConsistent(string x, string y, int sign)
    {
        Assert.Equal(sign, Math.Sign(NaturalFileNameComparer.Instance.Compare(x, y)));
        Assert.Equal(-sign, Math.Sign(NaturalFileNameComparer.Instance.Compare(y, x)));
    }
}

public sealed class ImageFolderTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "folder");
    private static string P(string name) => Path.Combine(Root, name);

    [Fact]
    public void StepsFollowNaturalOrderWithoutWrapping()
    {
        var folder = new ImageFolder(Root, [P("b10.jpg"), P("b2.jpg"), P("a.png")], P("b2.jpg"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal([P("a.png"), P("b2.jpg"), P("b10.jpg")], folder.Paths);
        Assert.Equal(1, folder.Index);
        Assert.Equal(P("a.png"), folder.Target(NavigationStep.Previous));
        Assert.Equal(P("b10.jpg"), folder.Target(NavigationStep.Next));
        Assert.Equal(P("a.png"), folder.Target(NavigationStep.First));
        Assert.Equal(P("b10.jpg"), folder.Target(NavigationStep.Last));

        Assert.True(folder.Select(P("B10.JPG")));
        Assert.Null(folder.Target(NavigationStep.Next));
        Assert.Null(folder.Target(NavigationStep.Last));
        Assert.True(folder.Select(P("a.png")));
        Assert.Null(folder.Target(NavigationStep.Previous));
        Assert.Null(folder.Target(NavigationStep.First));
        Assert.False(folder.Select(P("other.jpg")));
        Assert.Equal(2, folder.IndexOf(P("b10.jpg")));
        Assert.Equal(-1, folder.IndexOf(P("other.jpg")));
    }

    [Fact]
    public void CurrentFileMissingFromTheListIsAdded()
    {
        var folder = new ImageFolder(Root, [P("1.jpg"), P("3.jpg")], P("2.dat"), StringComparer.Ordinal);
        Assert.Equal(3, folder.Count);
        Assert.Equal(1, folder.Index);
        Assert.Equal(P("2.dat"), folder.Current);
    }

    [Fact]
    public void RemovingAFileKeepsThePosition()
    {
        var folder = new ImageFolder(Root, [P("1.jpg"), P("2.jpg"), P("3.jpg"), P("4.jpg")], P("3.jpg"), StringComparer.Ordinal);
        Assert.True(folder.Remove(P("1.jpg")));
        Assert.Equal(P("3.jpg"), folder.Current);
        Assert.True(folder.Remove(P("3.jpg"))); // the current file vanished: the next one takes its place
        Assert.Equal(P("4.jpg"), folder.Current);
        Assert.True(folder.Remove(P("4.jpg"))); // at the end: step back
        Assert.Equal(P("2.jpg"), folder.Current);
        Assert.False(folder.Remove(P("2.jpg"))); // the last file stays
        Assert.Equal(1, folder.Count);
    }

    [Fact]
    public void IndexedPositionsStayCorrectAfterRemovalsAndCaseInsensitiveSelection()
    {
        var files = Enumerable.Range(0, 10_000).Select(i => P($"img{i}.jpg")).ToArray();
        var folder = new ImageFolder(Root, files.Reverse(), files[5000], StringComparer.OrdinalIgnoreCase);
        foreach (var removed in new[] { 0, 4999, 9999 }) Assert.True(folder.Remove(files[removed].ToUpperInvariant()));
        Assert.Equal(files[5000], folder.Current);
        for (var i = 0; i < folder.Count; i++)
        {
            Assert.Equal(i, folder.IndexOf(folder.Paths[i].ToUpperInvariant()));
            Assert.True(folder.Select(folder.Paths[i]));
            Assert.Equal(i, folder.Index);
        }
        Assert.Equal(-1, folder.IndexOf(files[4999]));
    }
}

public sealed class ViewZoomTests
{
    [Theory]
    [InlineData(1.0, 1.25)]
    [InlineData(0.9, 1.0)]
    [InlineData(0.04, 0.05)]
    [InlineData(32.0, 32.0)]
    [InlineData(40.0, 32.0)]
    public void ZoomInGoesToTheNextStep(double from, double expected) => Assert.Equal(expected, ViewZoom.In(from), 6);

    [Theory]
    [InlineData(1.0, 0.75, 0.2)]
    [InlineData(1.1, 1.0, 0.2)]
    [InlineData(0.05, 0.03, 0.03)]  // a huge image's fit zoom is the floor
    [InlineData(0.05, 0.05, 0.2)]   // smallest step: stays
    public void ZoomOutStopsAtTheFitFloor(double from, double expected, double floor)
        => Assert.Equal(expected, ViewZoom.Out(from, floor), 6);

    [Fact]
    public void PanIsCentredWhenTheImageFitsAndStopsAtTheEdgesOtherwise()
    {
        var viewport = new DipSize(100, 80);
        Assert.Equal(new DipVector(0, 0), ViewZoom.ClampPan(new(50, 50), new DipSize(60, 40), viewport));
        Assert.Equal(new DipVector(-50, 10), ViewZoom.ClampPan(new(-70, 10), new DipSize(200, 120), viewport));
        Assert.Equal(new DipVector(50, -20), ViewZoom.ClampPan(new(70, -90), new DipSize(200, 120), viewport));
    }

    [Fact]
    public void ZoomAtKeepsThePointUnderTheAnchor()
    {
        // Anchor 30 DIP right of the centre over an image centred at the origin: doubling the size moves the
        // image 30 DIP left, so the same image point stays under the anchor.
        var after = ViewZoom.ZoomAt(new(0, 0), new(30, 0), new DipSize(100, 50), new DipSize(200, 100));
        Assert.Equal(new DipVector(-30, 0), after);
        Assert.Equal(new DipVector(10, -5), ViewZoom.ZoomAt(new(10, -5), new(10, -5), new DipSize(100, 50), new DipSize(300, 150)));
    }
}
