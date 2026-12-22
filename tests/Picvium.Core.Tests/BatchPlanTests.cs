using Picvium.Core.Batch;

namespace Picvium.Core.Tests;

public sealed class BatchPlanTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "batch-plan-tests");
    private static string P(string name) => Path.GetFullPath(Path.Combine(Root, name));

    [Fact]
    public void NamesKeepInputOrderDeduplicateAndUseTheStandardExtension()
    {
        var plan = BatchPlan.Create([P("가 나.jpeg"), P("other.jpg"), P("가 나.jpeg")], P("out"), "png", "pre-", "-post", true);
        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(P("out/pre-가 나-post_0001.png"), plan.Items[0].Target);
        Assert.Equal(P("out/pre-other-post_0002.png"), plan.Items[1].Target);
        Assert.All(plan.Items, i => Assert.Equal(BatchReason.None, i.SkipReason));
    }

    [Fact]
    public void AllInputsAreProtectedAndDuplicateOutputNamesAreSkipped()
    {
        var plan = BatchPlan.Create([P("a.bmp"), P("a.png"), P("one/b.bmp"), P("two/b.jpg")], Root, "png");
        Assert.Equal([BatchReason.SourceCollision, BatchReason.SourceCollision, BatchReason.None, BatchReason.DuplicateTarget],
            plan.Items.Select(i => i.SkipReason));
        var numbered = BatchPlan.Create([P("one/b.bmp"), P("two/b.jpg")], Root, "png", number: true);
        Assert.All(numbered.Items, i => Assert.Equal(BatchReason.None, i.SkipReason));
    }

    [Theory]
    [InlineData("../")]
    [InlineData("folder\\")]
    [InlineData("a:b")]
    [InlineData("*")]
    [InlineData("\n")]
    public void NamesCannotEscapeTheOutputFolder(string prefix)
        => Assert.Throws<ArgumentException>(() => BatchPlan.Create([P("a.bmp")], P("out"), "png", prefix));

    [Theory]
    [InlineData("CON.bmp")]
    [InlineData("nul.bmp")]
    [InlineData("COM1.bmp")]
    [InlineData("LPT².bmp")]
    [InlineData("a .bmp")]
    [InlineData("a..bmp")]
    public void PortableReservedOrTrailingNamesAreRejected(string name)
        => Assert.Throws<ArgumentException>(() => BatchPlan.Create([P(name)], P("out"), "png"));

    [Fact]
    public void EmptyExcessiveAndOverlongPlansAreRejectedWithoutTouchingDisk()
    {
        Assert.Throws<ArgumentException>(() => BatchPlan.Create([], P("out"), "png"));
        Assert.Throws<ArgumentException>(() => BatchPlan.Create(Enumerable.Range(0, BatchPlan.MaximumFiles + 1).Select(i => P($"{i}.bmp")), P("out"), "png"));
        Assert.Throws<ArgumentException>(() => BatchPlan.Create([P("a.bmp")], P("out"), "png", new string('a', 240)));
        Assert.Throws<ArgumentException>(() => BatchPlan.Create([P("a.bmp")], P("out"), "exe"));
    }
}
