using Picvium.Core.Editing;

namespace Picvium.Core.Tests;

public sealed class CurveAdjustmentTests
{
    [Fact]
    public void CurveInterpolatesWithoutOvershootAndNeutralIsIdentity()
    {
        var neutral=new CurveSettings();neutral.Validate();Assert.True(neutral.IsNeutral);
        Assert.Equal(.345678,neutral.Apply(.345678),12);
        var curve=new CurveSettings{Points=[new(0,0),new(.5,.25),new(1,1)]};curve.Validate();
        Assert.Equal(.125,curve.Apply(.25),12);Assert.Equal(.625,curve.Apply(.75),12);Assert.False(curve.IsNeutral);
        var zigzag=new CurveSettings{Points=[new(0,1),new(.25,0),new(.5,1),new(1,0)]};zigzag.Validate();
        for(var i=0;i<=10000;i++)Assert.InRange(zigzag.Apply(i/10000.0),0,1);
        Assert.Throws<ArgumentException>(()=>new CurveSettings{Points=[new(0,0),new(.5,.3),new(.5,.6),new(1,1)]}.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(()=>new CurveSettings{Points=[new(0,double.NaN),new(1,1)]}.Validate());
    }

    [Fact]
    public void CurveHistoryRetainsImmutablePointsAndCanUndoRedo()
    {
        var curve=new CurveSettings{Points=[new(0,0),new(.5,.7),new(1,1)]};
        var history=new EditHistory();history.Apply(ImageEdit.ToneCurve(curve));
        var changed=curve with{Points=curve.Points.SetItem(1,new(.5,.2))};
        Assert.Equal(.7,history.Edits[0].Curve!.Points[1].Y);Assert.Equal(.2,changed.Points[1].Y);
        Assert.True(history.Undo());Assert.Empty(history.Edits);Assert.True(history.Redo());
        Assert.Equal(curve,history.Edits[0].Curve);
    }
}
