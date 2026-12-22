using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class SlideshowNavigationTests
{
    [Fact]
    public void ManualSelectionContinuesFromChosenImageAndSkipsRemovedEntries()
    {
        var folder = new ImageFolder("folder", ["a", "b", "c", "d"], "a", StringComparer.Ordinal);
        var slides = new SlideshowSequence(folder.Paths, folder.Current, false, false);
        Assert.True(folder.Select("b"));
        Assert.True(slides.Select(folder.Current));
        Assert.True(folder.Remove("c"));
        Assert.Equal("d", slides.NextAvailable(folder));
        Assert.True(folder.Select("d"));
        Assert.Null(slides.NextAvailable(folder));
        Assert.True(folder.Select("a"));
        Assert.True(slides.Select(folder.Current));
        Assert.False(slides.Select("unknown"));
        Assert.Equal("b", slides.NextAvailable(folder));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepeatDoesNotSpinOnADeletedPlaylistOrShowTheCurrentImageAgain(bool random)
    {
        var slides = new SlideshowSequence(["a", "b", "c"], "a", random, true, new Random(42));
        var remaining = new ImageFolder("folder", ["a", "b", "new"], "a", StringComparer.Ordinal);
        Assert.Equal("b", slides.NextAvailable(remaining));
        Assert.True(remaining.Select("b"));
        Assert.Equal("a", slides.NextAvailable(remaining));
        Assert.True(remaining.Select("a"));
        Assert.True(remaining.Remove("b"));
        Assert.Null(slides.NextAvailable(remaining));
    }
}
