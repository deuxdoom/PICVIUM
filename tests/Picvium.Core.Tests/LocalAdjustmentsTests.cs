using System.Collections.Immutable;
using Picvium.Core.Editing;

namespace Picvium.Core.Tests;

public sealed class LocalAdjustmentsTests
{
    [Fact]
    public void RegionEffectsValidateRectangleAndStrengthWithoutChangingImageGeometry()
    {
        foreach (var create in new Func<RegionEffectSettings, ImageEdit>[] { ImageEdit.Mosaic, ImageEdit.RegionBlur })
        {
            Assert.Equal(10, create(new(new(10, 12, 20, 18))).Region!.Strength);
            foreach (var strength in new[] { 1d, 10d, 20d })
                Assert.Equal(strength, create(new(new(10, 12, 20, 18), strength)).Region!.Strength);
            Assert.Equal(new Picvium.Core.Imaging.ImagePixelSize(80, 60), create(new(new(10, 12, 20, 18))).SizeAfter(new(80, 60)));
            Assert.Throws<ArgumentOutOfRangeException>(() => create(new(new(-1, 0, 8, 8))));
            Assert.Throws<ArgumentOutOfRangeException>(() => create(new(new(0, 0, 0, 8))));
            Assert.Throws<ArgumentOutOfRangeException>(() => create(new(new(int.MaxValue, 0, 8, 8))));
            foreach (var strength in new[] { double.NaN, double.PositiveInfinity, -1, 0, .99, 20.01, 21, 100 })
                Assert.Throws<ArgumentOutOfRangeException>(() => create(new(new(0, 0, 8, 8), strength)));
        }
    }

    [Fact]
    public void CircularMaskHasAnExactOutsideAndSmoothMonotoneFeather()
    {
        Assert.Equal(1,LocalBrush.Weight(0,10,100));Assert.Equal(0,LocalBrush.Weight(10,10,100));
        Assert.Equal(0,LocalBrush.Weight(11,10,0));Assert.Equal(1,LocalBrush.Weight(9.99,10,0));
        Assert.Equal(1,LocalBrush.Weight(5,10,50));Assert.Equal(.5,LocalBrush.Weight(7.5,10,50),10);
        var previous=1.0;
        for(var i=0;i<=100;i++){var weight=LocalBrush.Weight(i/10.0,10,100);Assert.InRange(weight,0,previous);previous=weight;}
        Assert.Equal(new Picvium.Core.Imaging.PixelRect(0,0,5,6),LocalBrush.Bounds(new(1,2),3,new(20,10)));
    }

    [Fact]
    public void LocalSettingsAreImmutableValidatedAndHistoryKeepsExactCoordinates()
    {
        var source=new List<LocalEditPoint>{new(3,4)};var settings=new RedEyeSettings{Centers=source.ToImmutableArray()};
        var red=ImageEdit.RedEye(settings);source[0]=new(9,9);Assert.Equal(new(3,4),red.RedEyes!.Centers[0]);
        var repair=ImageEdit.SpotRepair(new(){Dabs=[new(new(5,6),new(10,11))],Radius=3});
        var history=new EditHistory();history.Apply(red);history.Apply(repair);history.Undo();history.Redo();Assert.Equal(repair,history.Edits[1]);
        Assert.Equal(new Picvium.Core.Imaging.ImagePixelSize(20,15),repair.SizeAfter(new(20,15)));
        foreach(var invalid in new[]{double.NaN,double.PositiveInfinity,0,257})
        {
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.RedEye(settings with{Radius=invalid}));
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.SpotRepair(new(){Radius=invalid}));
        }
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.RedEye(settings with{Centers=[new(-1,0)]}));
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.SpotRepair(new(){Dabs=[new(new(0,0),new(65535,0))]}));
        Assert.Equal(new LocalEditPoint(65534,0),ImageEdit.RedEye(settings with{Centers=[new(65534,0)]}).RedEyes!.Centers[0]);
        Assert.Throws<ArgumentException>(()=>ImageEdit.RedEye(settings with{Centers=Enumerable.Repeat(new LocalEditPoint(1,1),1025).ToImmutableArray()}));
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.RedEye(settings with{Threshold=.9}));
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.SpotRepair(new(){Amount=101}));
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.SpotRepair(new(){Feather=double.NaN}));
    }
}
