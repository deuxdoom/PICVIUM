using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

public sealed class EditorTextureTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-texture-").FullName;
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
    private async Task<string> Save(ImageEditorSession session,params ImageEdit[] steps)
    {var path=Path.Combine(_folder,Guid.NewGuid()+".png");await session.SaveAsync(steps,path,ImageEncoder.ForExtension("png")!,0,Token);return path;}

    [Fact]
    public async Task BilateralDenoiseReducesFlatNoisePreservesAnEdgeAndHonorsDetailProtection()
    {
        var noise=new FilmGrainSettings();
        var source=Write("noisy",128,48,(x,y)=>
        {var value=(ushort)((x<64?16001:49003)+noise.NoiseAt(x,y)*5000);return(value,value,value,65535);});
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var before=Read(source);var smooth=Read(await Save(session,ImageEdit.NoiseReduction(new(100,0))));
        var detail=Read(await Save(session,ImageEdit.NoiseReduction(new(100,100))));
        double Error(ushort[] pixels)
        {
            double sum=0;var count=0;
            for(var y=4;y<44;y++)for(var x=4;x<60;x++){sum+=Math.Pow(pixels[(y*128+x)*4]-16001,2);count++;}
            return sum/count;
        }
        Assert.True(Error(smooth)<Error(before)*.3,$"Denoise residual: {Error(smooth)/Error(before)}");
        Assert.True(Error(detail)>Error(smooth)*1.5);
        var edge=Enumerable.Range(4,40).Average(y=>(smooth[(y*128+64)*4]-smooth[(y*128+63)*4])/65535.0);
        Assert.InRange(edge,.47,.54);
        var blurred=Read(await Save(session,ImageEdit.Blur(new(2))));
        var blurEdge=Enumerable.Range(4,40).Average(y=>(blurred[(y*128+64)*4]-blurred[(y*128+63)*4])/65535.0);
        Assert.True(edge>blurEdge*3);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task TextureQ16AlphaNeutralPreviewExportAndSourceArePreserved(bool grain)
    {
        var source=Write("source",131,23,(x,y)=>((ushort)(13001+x*200),(ushort)(17003+y*1100),(ushort)(43009-x*100),(ushort)(x%5==0?0:x%3==0?32767:65535)));
        var original=Read(source);var hash=SHA256.HashData(File.ReadAllBytes(source));
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var neutral=grain?ImageEdit.FilmGrain(new()):ImageEdit.NoiseReduction(new());
        Assert.Equal((await session.RenderAsync([],Token)).Bgra,(await session.RenderAsync([neutral],Token)).Bgra);
        var edit=grain?ImageEdit.FilmGrain(new(70,2.5,79)):ImageEdit.NoiseReduction(new(80,40));
        var preview=await session.RenderAsync([edit],Token);var output=await Save(session,edit);
        using(var saved=new MagickImage(output))Assert.Equal(16U,saved.Depth);
        var actual=Read(output);Assert.NotEqual(original,actual);
        for(var i=0;i<original.Length;i+=4)
        {Assert.Equal(original[i+3],actual[i+3]);if(original[i+3]==0)Assert.Equal(original.AsSpan(i,3).ToArray(),actual.AsSpan(i,3).ToArray());}
        await using var exported=await ImageEditorSession.CreateAsync(output,null,Token);
        Assert.Equal(preview.Bgra,(await exported.RenderAsync([],Token)).Bgra);
        Assert.Equal(preview.Bgra,(await session.RenderAsync([edit],Token)).Bgra);
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
    }

    [Fact]
    public async Task GrainUsesTheFullPixelGridAfterGeometryAndIsDeterministicAcrossSessionsAndSeedChanges()
    {
        var source=Write("wide",3211,9,(_,_)=> (30001,32003,34009,32767));
        ImageEdit[] steps=[ImageEdit.Crop(new(3,0,3200,9)),ImageEdit.FilmGrain(new(65,3,42))];
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var preview=await session.RenderAsync(steps,Token);Assert.Equal(1600,preview.PixelSize.Width);
        await using var repeated=await ImageEditorSession.CreateAsync(source,null,Token);
        Assert.Equal(preview.Bgra,(await repeated.RenderAsync(steps,Token)).Bgra);
        var output=await Save(session,steps);await using var exported=await ImageEditorSession.CreateAsync(output,null,Token);
        Assert.Equal(preview.Bgra,(await exported.RenderAsync([],Token)).Bgra);
        steps[1]=ImageEdit.FilmGrain(new(65,3,43));Assert.NotEqual(preview.Bgra,(await session.RenderAsync(steps,Token)).Bgra);
    }

    [Fact]
    public async Task DenoiseInvisibleNeighborsCannotBleedAndFlatVisibleColorsStayConstant()
    {
        var source=Write("alpha",29,11,(x,_)=>x<17?((ushort)13001,(ushort)33003,(ushort)53009,(ushort)(x%2==0?32767:65535)):((ushort)65535,(ushort)0,(ushort)65535,(ushort)0));
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        Assert.Equal(Read(source),Read(await Save(session,ImageEdit.NoiseReduction(new(100,0)))));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task BothTextureFiltersCancelDuringProcessingAndTheEngineRemainsUsable(bool grain)
    {
        using var image=TestImages.Quadrants(2048,2048);using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Task.Run(()=>
        {
            cancellation.CancelAfter(5);
            ImageEncoder.Apply(image,grain?ImageEdit.FilmGrain(new(100)):ImageEdit.NoiseReduction(new(100)),cancellation.Token);
        },Token));
        using var next=TestImages.Solid(80,90,100,3,3);ImageEncoder.Apply(next,ImageEdit.NoiseReduction(new(10)),Token);Assert.Equal(3U,next.Width);
    }
}
