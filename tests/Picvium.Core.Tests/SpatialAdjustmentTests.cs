using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Core.Tests;

public sealed class SpatialAdjustmentTests
{
    [Fact]
    public void VignetteHasNeutralCenterSymmetricFeatherAndBothDirections()
    {
        Assert.Equal((.8,.4,.2),new VignetteSettings().Apply(.8,.4,.2,0,0));
        var dark=new VignetteSettings(50);dark.Validate();
        Assert.Equal((.8,.4,.2),dark.Apply(.8,.4,.2,.5,.5));Assert.Equal((.4,.2,.1),dark.Apply(.8,.4,.2,0,0));
        Assert.Equal(dark.Apply(.8,.4,.2,.1,.2),dark.Apply(.8,.4,.2,.9,.8));
        var light=new VignetteSettings(-50).Apply(.8,.4,.2,0,0);
        Assert.Equal(.9,light.R,12);Assert.Equal(.7,light.G,12);Assert.Equal(.6,light.B,12);
        Assert.Throws<ArgumentOutOfRangeException>(()=>new VignetteSettings(CenterX:double.NaN).Validate());
    }

    [Fact]
    public void StraightenSizeIsExactAtZeroAndMaximizesTheInnerRectangleAtOtherAngles()
    {
        Assert.Equal(new ImagePixelSize(100,80),new StraightenSettings().OutputSize(new(100,80)));
        Assert.Equal(new ImagePixelSize(142,142),new StraightenSettings(45,false).OutputSize(new(100,100)));
        Assert.Equal(new ImagePixelSize(70,70),new StraightenSettings(45).OutputSize(new(100,100)));
        Assert.Equal(new ImagePixelSize(73,73),new StraightenSettings(30).OutputSize(new(100,100)));
        Assert.Equal(new ImagePixelSize(80,46),new StraightenSettings(30).OutputSize(new(100,80)));
        foreach(var size in new[]{new ImagePixelSize(100,80),new(80,100),new(100,100)})
            for(var angle=1;angle<=45;angle++)
            {
                var output=new StraightenSettings(angle).OutputSize(size);var a=angle*Math.PI/180;
                Assert.True(output.Width*Math.Cos(a)+output.Height*Math.Sin(a)<=size.Width+1e-6);
                Assert.True(output.Width*Math.Sin(a)+output.Height*Math.Cos(a)<=size.Height+1e-6);
                Assert.Equal(output,new StraightenSettings(-angle).OutputSize(size));
            }
    }
}
