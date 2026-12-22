using Picvium.Core.Editing;

namespace Picvium.Core.Tests;

public sealed class ToneAdjustmentTests
{
    [Fact]
    public void LevelsMapsEndpointsAndMiddleWithoutQuantizingSourcePrecision()
    {
        var settings=new LevelsSettings(20,220,2);settings.Validate();
        Assert.Equal(0,settings.Apply(20/255.0));Assert.Equal(1,settings.Apply(220/255.0));
        Assert.Equal(Math.Sqrt(.5),settings.Apply(120/255.0),12);
        Assert.Equal(0,settings.Apply(0));Assert.Equal(1,settings.Apply(1));
        Assert.NotEqual(settings.Apply(12345/65535.0),settings.Apply(12346/65535.0));
        Assert.Throws<ArgumentOutOfRangeException>(()=>new LevelsSettings(200,100).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(()=>new LevelsSettings(Gamma:double.NaN).Validate());
    }

    [Fact]
    public void VibranceBoostsLowChromaMoreAndProtectsWarmSkinHues()
    {
        var effect=new VibranceSettings(100);
        static double Chroma((double R,double G,double B) c)=>Math.Max(c.R,Math.Max(c.G,c.B))-Math.Min(c.R,Math.Min(c.G,c.B));
        var low=effect.Apply(.4,.5,.4);var high=effect.Apply(.1,.8,.1);
        Assert.True(Chroma(low)/.1>Chroma(high)/.7);
        Assert.Equal((.5,.5,.5),effect.Apply(.5,.5,.5));Assert.Equal((1.0,0.0,0.0),effect.Apply(1,0,0));
        var skin=effect.Apply(.6,.5,.4);var cool=effect.Apply(.4,.6,.5);
        Assert.True(Chroma(skin)<Chroma(cool));
        var gray=new VibranceSettings(-100).Apply(.3,.6,.2);Assert.Equal(gray.R,gray.G);Assert.Equal(gray.G,gray.B);
        Assert.Equal((.3,.6,.2),new VibranceSettings().Apply(.3,.6,.2));
    }

    [Fact]
    public void HistogramCountsActualChannelsAndIgnoresOnlyFullyTransparentPixels()
    {
        var histogram=RgbHistogram.Compute([1,2,3,255, 4,5,6,128, 7,8,9,0],TestContext.Current.CancellationToken);
        Assert.Equal(2,histogram.SampleCount);Assert.Equal(1,histogram.Red[3]);Assert.Equal(1,histogram.Red[6]);
        Assert.Equal(1,histogram.Green[2]);Assert.Equal(1,histogram.Blue[4]);Assert.Equal(0,histogram.Red[9]);
        Assert.Equal(2,histogram.Red.Sum());Assert.Equal(2,histogram.Green.Sum());Assert.Equal(2,histogram.Blue.Sum());
    }
}
