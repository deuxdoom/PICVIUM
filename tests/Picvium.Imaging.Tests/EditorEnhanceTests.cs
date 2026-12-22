using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

public sealed class EditorEnhanceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-enhance-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Write(string name, int width, int height, Func<int,int,(ushort R,ushort G,ushort B,ushort A)> pixel)
    {
        var rgba=new ushort[width*height*4];
        for(var y=0;y<height;y++)for(var x=0;x<width;x++)
        { var p=pixel(x,y);var i=(y*width+x)*4;rgba[i]=p.R;rgba[i+1]=p.G;rgba[i+2]=p.B;rgba[i+3]=p.A; }
        var path=Path.Combine(_folder,name+".png");
        using var image=TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(),(uint)width,(uint)height,StorageType.Short,PixelMapping.RGBA);
        image.Depth=16;image.Write(path,MagickFormat.Png);return path;
    }
    private static ushort[] Read(string path)
    {using var image=new MagickImage(path);using var pixels=image.GetPixels();return pixels.ToShortArray(PixelMapping.RGBA)!;}
    private async Task<string> Save(ImageEditorSession session, params ImageEdit[] edits)
    {var output=Path.Combine(_folder,Guid.NewGuid()+".png");await session.SaveAsync(edits,output,ImageEncoder.ForExtension("png")!,0,Token);return output;}
    private static ImageEdit Step(EditKind kind,double amount)=>kind switch
    {EditKind.ShadowsHighlights=>ImageEdit.ShadowsHighlights(new(amount,amount)),EditKind.Clarity=>ImageEdit.Clarity(new(amount,12)),EditKind.Blur=>ImageEdit.Blur(new(12)),_=>ImageEdit.AutoEnhance(new(amount))};

    [Theory]
    [InlineData(EditKind.ShadowsHighlights)][InlineData(EditKind.Clarity)][InlineData(EditKind.AutoEnhance)]
    public async Task ExactQ16PreviewApplyExportAreDeterministicPreserveAlphaAndOriginal(EditKind kind)
    {
        var source=Write("source",97,17,(x,y)=>((ushort)(6001+x*480),(ushort)(7007+x*460),(ushort)(8009+x*440),(ushort)(x%7==0?0:x%3==0?32767:65535)));
        var hash=SHA256.HashData(File.ReadAllBytes(source));var original=Read(source);
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var basis=await session.RenderAsync([],Token);
        Assert.Equal(basis.Bgra,(await session.RenderAsync([Step(kind,0)],Token)).Bgra);
        var step=Step(kind,80);var preview=await session.RenderAsync([step],Token);
        Assert.NotEqual(basis.Bgra,preview.Bgra);
        Assert.Equal(preview.Bgra,(await session.RenderAsync([step],Token)).Bgra);
        var output=await Save(session,step);using(var saved=new MagickImage(output))Assert.Equal(16U,saved.Depth);
        var actual=Read(output);Assert.Contains(actual.Where((v,i)=>i%4!=3),v=>v%257!=0);
        for(var i=0;i<original.Length;i+=4)
        {
            Assert.Equal(original[i+3],actual[i+3]);
            if(original[i+3]==0)Assert.Equal(original.AsSpan(i,3).ToArray(),actual.AsSpan(i,3).ToArray());
        }
        await using var savedSession=await ImageEditorSession.CreateAsync(output,null,Token);
        Assert.Equal(preview.Bgra,(await savedSession.RenderAsync([],Token)).Bgra);
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>session.RenderAsync([step],cancellation.Token));
    }

    [Fact]
    public async Task ToneRecoveryMovesDarkAndBrightPixelsSelectivelyWithoutReversingTheRamp()
    {
        var source=Write("ramp",256,1,(x,_)=>{var v=(ushort)(x*257);return(v,v,v,65535);});
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var actual=Read(await Save(session,ImageEdit.ShadowsHighlights(new(100,100))));
        Assert.Equal(0,actual[0]);Assert.Equal(65535,actual[255*4]);
        Assert.True(actual[40*4]>40*257);Assert.True(actual[215*4]<215*257);
        for(var x=1;x<256;x++)Assert.True(actual[x*4]>=actual[(x-1)*4]);
    }

    [Fact]
    public async Task ClarityAffectsBroadDetailMoreThanSmallRadiusSharpenAndLeavesFlatFieldsAndAlphaEdgesUnchanged()
    {
        var source=Write("wave",257,9,(x,_)=>{var v=(ushort)Math.Round((.5+.1*Math.Sin(x*2*Math.PI/128))*65535);return(v,v,v,65535);});
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var original=Read(source);var clarity=Read(await Save(session,ImageEdit.Clarity(new(100,24))));
        var sharp=Read(await Save(session,ImageEdit.Sharpen(new(100,1))));
        var center=32*4;Assert.True(clarity[center]-original[center]>1000);
        Assert.True(clarity[center]-original[center]>Math.Abs(sharp[center]-original[center])*10);
        var softened=Read(await Save(session,ImageEdit.Clarity(new(-100,24))));Assert.True(softened[center]<original[center]);
        var flat=Write("flat-alpha",37,7,(x,_)=>x<20?((ushort)12345,(ushort)30123,(ushort)54321,(ushort)(x%2==0?32767:65535)):((ushort)65535,(ushort)0,(ushort)0,(ushort)0));
        await using var flatSession=await ImageEditorSession.CreateAsync(flat,null,Token);
        var flatOriginal=Read(flat);var flatResult=Read(await Save(flatSession,ImageEdit.Clarity(new(100,8))));
        for(var i=0;i<flatOriginal.Length;i++)Assert.InRange(Math.Abs(flatOriginal[i]-flatResult[i]),0,2);
    }

    [Fact]
    public async Task AutoUsesFullImageStatisticsAfterHistoryAndBeforeProxyResize()
    {
        // Alternating narrow stripes disappear in the bounded proxy; their full-image histogram must still be used.
        var source=Write("stripes",3202,5,(x,_)=>{var v=(ushort)(x%2==0?11003:47009);return(v,(ushort)(v*.98),(ushort)(v*.96),65535);});
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        ImageEdit[] edits=[ImageEdit.AdjustColor(new(){Brightness=5}),ImageEdit.Crop(new(0,0,3200,5)),ImageEdit.AutoEnhance(new(100))];
        var preview=await session.RenderAsync(edits,Token);Assert.Equal(1600,preview.PixelSize.Width);
        var output=await Save(session,edits);
        await using var exported=await ImageEditorSession.CreateAsync(output,null,Token);
        Assert.Equal(preview.Bgra,(await exported.RenderAsync([],Token)).Bgra);
        Assert.Equal(preview.Bgra,(await session.RenderAsync(edits,Token)).Bgra);
    }

    [Fact]
    public async Task AutoIgnoresInvisibleColorsProtectsUniformScenesAndReducesSmallNeutralCast()
    {
        var source=Write("cast",100,1,(x,_)=>{var v=(ushort)(9001+x*420);return((ushort)(v*1.05),v,(ushort)(v*.95),65535);});
        var padded=Write("padded",200,1,(x,_)=>x<100?((ushort)((9001+x*420)*1.05),(ushort)(9001+x*420),(ushort)((9001+x*420)*.95),(ushort)65535):((ushort)0,(ushort)65535,(ushort)0,(ushort)0));
        await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        await using var paddedSession=await ImageEditorSession.CreateAsync(padded,null,Token);
        var edit=ImageEdit.AutoEnhance(new(100));var result=Read(await Save(session,edit));var other=Read(await Save(paddedSession,edit));
        Assert.Equal(result,other.Take(result.Length).ToArray());
        var i=50*4;var before=Read(source);Assert.True((result[i]-result[i+2])/(double)result[i+1]<(before[i]-before[i+2])/(double)before[i+1]);
        var flat=Write("flat",23,5,(_,_)=> (17321,26003,44009,32767));
        await using var flatSession=await ImageEditorSession.CreateAsync(flat,null,Token);
        Assert.Equal(Read(flat),Read(await Save(flatSession,edit)));
        var hidden=Write("invisible",23,5,(_,_)=> (17321,26003,44009,0));
        await using var hiddenSession=await ImageEditorSession.CreateAsync(hidden,null,Token);
        Assert.Equal(Read(hidden),Read(await Save(hiddenSession,edit)));
    }

    [Theory]
    [InlineData(EditKind.ShadowsHighlights)][InlineData(EditKind.Clarity)][InlineData(EditKind.AutoEnhance)]
    [InlineData(EditKind.Blur)]
    public async Task RunningEffectsObserveCancellationAndReleaseNativeResources(EditKind kind)
    {
        using var image=TestImages.Quadrants(2048,2048);
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Task.Run(()=>
        {
            cancellation.CancelAfter(5);
            ImageEncoder.Apply(image,Step(kind,100),cancellation.Token);
        },Token));
        // The interrupted native operation remains disposable; a subsequent engine render is usable.
        using var next=TestImages.Solid(64,128,192,3,3);
        ImageEncoder.Apply(next,ImageEdit.ShadowsHighlights(new(20,20)),Token);
        Assert.Equal(3U,next.Width);
    }
}
