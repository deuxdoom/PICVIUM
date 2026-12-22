using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Core.Tests;

public sealed class EnhanceAdjustmentsTests
{
    [Fact]
    public void ToneMasksAreMonotoneEndpointPreservingAndSelectiveEvenAtExtremes()
    {
        foreach (var shadow in new[] { -100, 0, 100 })
        foreach (var highlight in new[] { -100, 0, 100 })
        {
            var settings = new ShadowsHighlightsSettings(shadow, highlight);
            Assert.Equal(0, settings.Apply(0)); Assert.Equal(1, settings.Apply(1));
            var previous = 0.0;
            for (var i = 1; i <= 4096; i++)
            {
                var current = settings.Apply(i / 4096.0);
                Assert.InRange(current, previous, 1); previous = current;
            }
        }
        var lift = new ShadowsHighlightsSettings(100);
        Assert.True(lift.Apply(.2) > .2); Assert.True(lift.Apply(.2) - .2 > lift.Apply(.8) - .8);
        var recover = new ShadowsHighlightsSettings(0, 100);
        Assert.True(recover.Apply(.8) < .8); Assert.True(.8 - recover.Apply(.8) > .2 - recover.Apply(.2));
        Assert.Equal(.35, new ShadowsHighlightsSettings().Apply(.35));
    }

    [Fact]
    public void LuminanceMappingPreservesHueWithoutClippingSaturatedChannels()
    {
        foreach (var target in new[] { 0, .1, .5, .9, 1 })
        {
            var (r,g,b) = LuminanceTone.Map(.9,.4,.1,target);
            Assert.InRange(r,0,1); Assert.InRange(g,0,1); Assert.InRange(b,0,1);
            Assert.Equal(target,LuminanceTone.Of(r,g,b),10);
            if (target is > 0 and < 1) Assert.Equal((.4-.1)/(.9-.1),(g-b)/(r-b),10);
        }
        Assert.Equal((.3,.3,.3),LuminanceTone.Map(0,0,0,.3));
        Assert.Equal((.3,.3,.3),LuminanceTone.Map(1,1,1,.3));
    }

    [Fact]
    public void InvalidNonFiniteAndOutOfRangeInputsAreRejectedBeforeHistory()
    {
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, -101, 101 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.ShadowsHighlights(new(invalid)));
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.ShadowsHighlights(new(0,invalid)));
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.Clarity(new(invalid)));
        }
        foreach (var invalid in new[] { double.NaN, double.NegativeInfinity, -1, 101 })
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.AutoEnhance(new(invalid)));
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.Clarity(new(50,4.9)));
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.Clarity(new(50,101)));
    }

    [Fact]
    public void EnhanceStepsKeepDimensionsAndHistoryRestoresAllSettings()
    {
        ImageEdit[] steps=[ImageEdit.ShadowsHighlights(new(50,30)),ImageEdit.Clarity(new(-20,40)),ImageEdit.AutoEnhance(new(70))];
        var history=new EditHistory();foreach(var step in steps) history.Apply(step);
        Assert.Equal(new ImagePixelSize(320,200),history.SizeAfter(new(320,200)));
        Assert.True(history.Undo());Assert.True(history.Redo());Assert.Equal(steps,history.Edits);
    }
}
