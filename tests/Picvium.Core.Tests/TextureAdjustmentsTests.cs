using Picvium.Core.Editing;

namespace Picvium.Core.Tests;

public sealed class TextureAdjustmentsTests
{
    [Fact]
    public void GrainIsCoordinateDeterministicBalancedAndChangesWithSeedAndSize()
    {
        var settings=new FilmGrainSettings(100);
        double sum=0;var changedSeed=0;var changedSize=0;
        for(var y=0;y<128;y++)for(var x=0;x<128;x++)
        {
            var value=settings.NoiseAt(x,y);Assert.InRange(value,-1,1);
            Assert.Equal(value,new FilmGrainSettings(100).NoiseAt(x,y));sum+=value;
            if(value!=(settings with{Seed=42}).NoiseAt(x,y))changedSeed++;
            if(value!=(settings with{Size=3}).NoiseAt(x,y))changedSize++;
        }
        Assert.InRange(sum/(128*128),-.01,.01);Assert.True(changedSeed>16000);Assert.True(changedSize>16000);
        var fine=Enumerable.Range(0,256).Select(x=>settings.NoiseAt(x,2)).ToArray();
        var coarse=Enumerable.Range(0,256).Select(x=>(settings with{Size=5}).NoiseAt(x,2)).ToArray();
        static double Roughness(double[] data)=>data.Zip(data.Skip(1),(a,b)=>Math.Abs(a-b)).Average();
        Assert.True(Roughness(coarse)<Roughness(fine)/3);
    }

    [Fact]
    public void TextureInputsRejectNonFiniteAndOutOfRangeValues()
    {
        foreach(var invalid in new[]{double.NaN,double.PositiveInfinity,-1,101})
        {
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.NoiseReduction(new(invalid)));
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.NoiseReduction(new(50,invalid)));
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.FilmGrain(new(invalid)));
        }
        foreach(var invalid in new[]{double.NaN,double.NegativeInfinity,.9,10.1})
            Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEdit.FilmGrain(new(50,invalid)));
        var history=new EditHistory();var grain=ImageEdit.FilmGrain(new(42,2.5,uint.MaxValue));
        history.Apply(grain);history.Undo();history.Redo();Assert.Equal(grain,Assert.Single(history.Edits));
    }
}
