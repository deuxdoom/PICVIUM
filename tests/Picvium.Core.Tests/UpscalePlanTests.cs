using Picvium.Core.Imaging;

namespace Picvium.Core.Tests;

// T5A-02: ImageUpscaler's AI steps and limits (UpscalePipeline/UpscalePreflight): every step infers 4×.
public sealed class UpscalePlanTests
{
    [Theory]
    [InlineData(2, new[] { 2 }, 400, 300)]
    [InlineData(4, new[] { 4 }, 400, 300)]
    [InlineData(8, new[] { 2, 4 }, 800, 600)]
    public void StepsAndLargestFrameFollowTheFourTimesInference(int scale, int[] steps, int workingWidth, int workingHeight)
    {
        var plan = UpscalePlan.Create(new ImagePixelSize(100, 75), scale)!;
        Assert.Equal(steps, plan.Steps);
        Assert.Equal(new ImagePixelSize(100 * scale, 75 * scale), plan.Output);
        Assert.Equal(new ImagePixelSize(workingWidth, workingHeight), plan.LargestWorking);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(16)]
    public void OnlyTheOfferedScalesArePlanned(int scale)
    {
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(10, 10), scale));
        Assert.Equal([2, 4, 8], UpscalePlan.Scales);
    }

    [Fact]
    public void LimitsApplyToTheInternalFourTimesFrame()
    {
        // 48 MP: 1732×1732 at 4× is 47,997,184 pixels; 1733×1733 is over. 2× is limited like 4×.
        Assert.NotNull(UpscalePlan.Create(new ImagePixelSize(1732, 1732), 2));
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(1733, 1733), 2));
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(1733, 1733), 4));
        Assert.NotNull(UpscalePlan.Create(new ImagePixelSize(866, 866), 8));
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(867, 867), 8));
        // 32,768 px per side.
        Assert.NotNull(UpscalePlan.Create(new ImagePixelSize(8192, 10), 4));
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(8193, 10), 4));
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(10, 4097), 8));
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(0, 10), 4));
        Assert.Null(UpscalePlan.Create(new ImagePixelSize(int.MaxValue, int.MaxValue), 8));
    }
}
