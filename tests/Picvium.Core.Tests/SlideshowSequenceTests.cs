using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class SlideshowSequenceTests
{
    [Fact]
    public void RandomCyclesVisitEachFileOnceAndDoNotRepeatTheBoundaryFile()
    {
        var sequence = new SlideshowSequence(["a", "b", "c", "d"], "b", true, true, new Random(17));
        var first = new[] { "b", sequence.Next(), sequence.Next(), sequence.Next() };
        Assert.Equal(4, first.Distinct().Count());
        var second = new[] { sequence.Next(), sequence.Next(), sequence.Next(), sequence.Next() };
        Assert.Equal(4, second.Distinct().Count()); Assert.NotEqual(first[^1], second[0]);
    }
    [Fact]
    public void SortedOrderStopsAtTheEndUnlessRepeatWasRequested()
    {
        var once = new SlideshowSequence(["a", "b", "c"], "b", false, false);
        Assert.Equal("c", once.Next()); Assert.Null(once.Next());
        var repeat = new SlideshowSequence(["a", "b", "c"], "c", false, true);
        Assert.Equal("a", repeat.Next());
        var folder = new ImageFolder("folder", ["a", "b"], "a", StringComparer.Ordinal, wrap: true);
        Assert.Equal("b", folder.Target(NavigationStep.Previous)); folder.Select("b"); Assert.Equal("a", folder.Target(NavigationStep.Next));
    }
}
