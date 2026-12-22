using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

public sealed class EditorLocalTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-local-").FullName;
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    public void Dispose()=>Directory.Delete(_folder,true);
    private string Write(string name,int width,int height,Func<int,int,(ushort R,ushort G,ushort B,ushort A)> sample)
    {
        var rgba=new ushort[width*height*4];
        for(var y=0;y<height;y++)for(var x=0;x<width;x++)
        {var p=sample(x,y);var i=(y*width+x)*4;rgba[i]=p.R;rgba[i+1]=p.G;rgba[i+2]=p.B;rgba[i+3]=p.A;}
        var path=Path.Combine(_folder,name+".png");
        using var image=TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(),(uint)width,(uint)height,StorageType.Short,PixelMapping.RGBA);
        image.Depth=16;image.Write(path,MagickFormat.Png);return path;
    }
    private static ushort[] Read(string path)
    {using var image=new MagickImage(path);using var pixels=image.GetPixels();return pixels.ToShortArray(PixelMapping.RGBA)!;}
    private async Task<string> Save(ImageEditorSession session,params ImageEdit[] edits)
    {var path=Path.Combine(_folder,Guid.NewGuid()+".png");await session.SaveAsync(edits,path,ImageEncoder.ForExtension("png")!,0,Token);return path;}

    [Fact]
    public async Task RedEyeChangesOnlyRedDominanceInsideTheChosenFeatheredPupil()
    {
        var source=Write("red",32,24,(x,y)=>x==8&&y==11?((ushort)40003,(ushort)30001,(ushort)15007,(ushort)65535)
            :x==8&&y==13?((ushort)9001,(ushort)10003,(ushort)50009,(ushort)65535)
            :((ushort)50003,(ushort)10001,(ushort)8007,(ushort)(x==7?0:x==8?32767:65535)));
        var original=Read(source);await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var actual=Read(await Save(session,ImageEdit.RedEye(new(){Centers=[new(8,12)],Radius=4,Feather=100})));
        Assert.Equal(9004,actual[(12*32+8)*4]); // Mean of the actual green/blue Q16 samples.
        Assert.InRange(actual[(12*32+11)*4],9005,50002);
        for(var y=0;y<24;y++)for(var x=0;x<32;x++)
        {
            var i=(y*32+x)*4;Assert.Equal(original[i+3],actual[i+3]);
            Assert.Equal(original[i+1],actual[i+1]);Assert.Equal(original[i+2],actual[i+2]);
            if((x-8)*(x-8)+(y-12)*(y-12)>=16 || original[i+3]==0 || x==8&&y is 11 or 13)
                Assert.Equal(original[i],actual[i]);
        }
        Assert.Equal(original[(12*32+24)*4],actual[(12*32+24)*4]);
    }

    [Fact]
    public async Task SampleRepairTransfersRealTextureOnlyInsideTheMaskAndKeepsTargetAlpha()
    {
        var source=Write("texture",32,20,(x,y)=>((ushort)(1001+x*1300+y*47),(ushort)(40003-y*1300+x*11),(ushort)(17009+x*y*13),(ushort)(x>=16?32767:65535)));
        var original=Read(source);await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var actual=Read(await Save(session,ImageEdit.SpotRepair(new(){Dabs=[new(new(5,10),new(23,10))],Radius=4,Feather=50})));
        for(var y=0;y<20;y++)for(var x=0;x<32;x++)
        {
            var i=(y*32+x)*4;Assert.Equal(original[i+3],actual[i+3]);var distance=(x-23)*(x-23)+(y-10)*(y-10);
            if(distance>=16)Assert.Equal(original.AsSpan(i,4).ToArray(),actual.AsSpan(i,4).ToArray());
            else if(distance<=4)
                Assert.Equal(original.AsSpan((y*32+x-18)*4,3).ToArray(),actual.AsSpan(i,3).ToArray());
        }
        var center=(10*32+23)*4;Assert.NotEqual(original[center],actual[center]);
        var feather=(10*32+26)*4;Assert.InRange(actual[feather],original[(10*32+8)*4]+1,original[feather]-1);
    }

    [Fact]
    public async Task OverlappingDabsAlwaysSampleTheUnmodifiedInputAndClipBothGridsAtEdges()
    {
        var source=Write("overlap",40,12,(x,y)=>((ushort)(1001+x*1000),(ushort)(2003+y*2000),(ushort)(3007+x*300),(ushort)(x==0?0:65535)));
        var original=Read(source);await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var actual=Read(await Save(session,ImageEdit.SpotRepair(new(){Dabs=[new(new(10,5),new(20,5)),new(new(20,5),new(30,5))],Radius=3,Feather=0})));
        Assert.Equal(original.AsSpan((5*40+10)*4,3).ToArray(),actual.AsSpan((5*40+20)*4,3).ToArray());
        Assert.Equal(original.AsSpan((5*40+20)*4,3).ToArray(),actual.AsSpan((5*40+30)*4,3).ToArray());
        var edge=Read(await Save(session,ImageEdit.SpotRepair(new(){Dabs=[new(new(0,0),new(38,10))],Radius=4,Feather=0})));
        Assert.Equal(original.AsSpan((10*40+38)*4,4).ToArray(),edge.AsSpan((10*40+38)*4,4).ToArray()); // Invisible sample.
        Assert.Equal(original.AsSpan((9*40+37)*4,4).ToArray(),edge.AsSpan((9*40+37)*4,4).ToArray()); // Source outside.
        Assert.Equal(original.AsSpan(1*4,3).ToArray(),edge.AsSpan((10*40+39)*4,3).ToArray());
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task LocalQ16PreviewExportNeutralAndOriginalArePreservedAfterGeometry(bool repair)
    {
        var source=Write("geometry",35,21,(x,y)=>((ushort)(45001+x*200),(ushort)(12003+y*700),(ushort)(5009+x*90),(ushort)(x%5==0?32767:65535)));
        var hash=SHA256.HashData(File.ReadAllBytes(source));await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        ImageEdit[] geometry=[ImageEdit.RotateRight,ImageEdit.Crop(new(2,3,17,29))];
        var neutral=repair?ImageEdit.SpotRepair(new()):ImageEdit.RedEye(new());
        Assert.Equal((await session.RenderAsync(geometry,Token)).Bgra,(await session.RenderAsync([..geometry,neutral],Token)).Bgra);
        var local=repair?ImageEdit.SpotRepair(new(){Dabs=[new(new(4,5),new(12,20))],Radius=3})
            :ImageEdit.RedEye(new(){Centers=[new(8,12)],Radius=5});
        ImageEdit[] steps=[..geometry,local];var preview=await session.RenderAsync(steps,Token);Assert.Equal(new Picvium.Core.Imaging.ImagePixelSize(17,29),preview.ImageSize);
        Assert.NotEqual((await session.RenderAsync(geometry,Token)).Bgra,preview.Bgra);
        var output=await Save(session,steps);using(var saved=new MagickImage(output))Assert.Equal(16U,saved.Depth);
        await using var exported=await ImageEditorSession.CreateAsync(output,null,Token);
        Assert.Equal(preview.Bgra,(await exported.RenderAsync([],Token)).Bgra);Assert.Equal(preview.Bgra,(await session.RenderAsync(steps,Token)).Bgra);
        if(repair)
        {
            var pixels=Read(output); // Rotated/cropped (4,5) maps back to original (8,14).
            var original=Read(source);Assert.Equal(original.AsSpan((14*35+8)*4,3).ToArray(),pixels.AsSpan((20*17+12)*4,3).ToArray());
        }
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void OutsideCentersAreRejectedBeforeModifyingAnyPixel(bool repair)
    {
        using var image=TestImages.Quadrants(20,10);using var before=image.GetPixels();var original=before.ToShortArray(PixelMapping.RGBA)!;
        var step=repair?ImageEdit.SpotRepair(new(){Dabs=[new(new(0,0),new(20,3))]})
            :ImageEdit.RedEye(new(){Centers=[new(20,3)]});
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageEncoder.Apply(image,step,Token));
        using var after=image.GetPixels();Assert.Equal(original,after.ToShortArray(PixelMapping.RGBA));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task LocalProcessingCancelsBetweenRowsAndLeavesTheEngineUsable(bool repair)
    {
        using var image=TestImages.Solid(240,30,20,1024,1024);using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(Token);
        var step=repair?ImageEdit.SpotRepair(new(){Dabs=Enumerable.Repeat(new RepairDab(new(256,256),new(768,768)),100).ToImmutableArray(),Radius=256})
            :ImageEdit.RedEye(new(){Centers=Enumerable.Repeat(new LocalEditPoint(512,512),100).ToImmutableArray(),Radius=256});
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Task.Run(()=>{cancellation.CancelAfter(5);ImageEncoder.Apply(image,step,cancellation.Token);},Token));
        using var next=TestImages.Solid(240,30,20,3,3);ImageEncoder.Apply(next,ImageEdit.RedEye(new(){Centers=[new(1,1)],Radius=1}),Token);Assert.Equal(3U,next.Width);
    }
}
