using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class EditorSpatialTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-spatial-").FullName;
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    public void Dispose()=>Directory.Delete(_folder,true);

    [Fact]
    public async Task VignetteUsesPixelCentersPreservesQ16AlphaAndMatchesFullExport()
    {
        var rgba=new ushort[9*7*4];
        for(var i=0;i<rgba.Length;i+=4){rgba[i]=12345;rgba[i+1]=30123;rgba[i+2]=54321;rgba[i+3]=(ushort)(i%12==0?32767:65535);}
        var path=Path.Combine(_folder,"source.png");
        using(var image=TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(),9,7,StorageType.Short,PixelMapping.RGBA))
        {image.Depth=16;image.Write(path,MagickFormat.Png);}
        var hash=SHA256.HashData(File.ReadAllBytes(path));await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var basis=await session.RenderAsync([],Token);Assert.Equal(basis.Bgra,(await session.RenderAsync([ImageEdit.Vignette(new())],Token)).Bgra);
        var settings=new VignetteSettings(60,.4,.6,1.2,70);var edit=ImageEdit.Vignette(settings);
        var live=await ImageEditorSession.PreviewEditAsync(basis,edit,Token);var full=await session.RenderAsync([edit],Token);
        var target=Path.Combine(_folder,"vignette.png");await session.SaveAsync([edit],target,ImageEncoder.ForExtension("png")!,0,Token);
        using var saved=new MagickImage(target);Assert.Equal(16U,saved.Depth);using var pixels=saved.GetPixels();var values=pixels.ToShortArray(PixelMapping.RGBA)!;
        for(var i=0;i<rgba.Length;i+=4)
        {
            Assert.Equal(rgba[i+3],values[i+3]);
            var expected=settings.Apply(rgba[i]/65535.0,rgba[i+1]/65535.0,rgba[i+2]/65535.0,(i/4%9+.5)/9,(i/4/9+.5)/7);
            double[] channels=[expected.R,expected.G,expected.B];
            for(var c=0;c<3;c++){Assert.InRange(Math.Abs(values[i+c]-(int)Math.Round(channels[c]*65535)),0,1);Assert.InRange(Math.Abs(live.Bgra[i+c]-full.Bgra[i+c]),0,2);}
        }
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task StraightenUsesExactViewportTransparentOrAutoCroppedEdgesAndThenCrop(bool autoCrop)
    {
        var path=Path.Combine(_folder,"source.png");using(var image=TestImages.Quadrants(64,48))image.Write(path,MagickFormat.Png);
        var hash=SHA256.HashData(File.ReadAllBytes(path));await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var original=await session.RenderAsync([],Token);Assert.Equal(original.Bgra,(await session.RenderAsync([ImageEdit.Straighten(new())],Token)).Bgra);
        var settings=new StraightenSettings(30,autoCrop);var edit=ImageEdit.Straighten(settings);var expected=settings.OutputSize(new(64,48));
        var frame=await session.RenderAsync([edit],Token);Assert.Equal(expected,frame.ImageSize);Assert.Equal(expected,frame.PixelSize);
        var live=await ImageEditorSession.PreviewEditAsync(original,edit,Token);Assert.Equal(expected,live.ImageSize);Assert.Equal(frame.Bgra,live.Bgra);
        if(autoCrop)Assert.All(frame.Bgra.Where((_,i)=>i%4==3),a=>Assert.Equal(255,a));
        else
        {
            Assert.Equal(0,frame.Bgra[3]);Assert.Equal(0,frame.Bgra[(expected.Width-1)*4+3]);
            Assert.Equal([0,255,0,255],TestImages.Rgba(frame.Bgra,expected.Width,60,37));
            Assert.Equal([0,0,255,255],TestImages.Rgba(frame.Bgra,expected.Width,20,37));
        }
        ImageEdit[] steps=[edit,ImageEdit.Crop(new(10,10,20,10))];var target=Path.Combine(_folder,"straight.png");
        await session.SaveAsync(steps,target,ImageEncoder.ForExtension("png")!,0,Token);using var decoded=ImageDecoder.Decode(target,Token);
        Assert.Equal(new ImagePixelSize(20,10),decoded.Size);
        var committed=await session.RenderAsync(steps,Token);var exported=TestImages.CopyOut(decoded);
        for(var i=0;i<exported.Length;i++)Assert.InRange(Math.Abs(committed.Bgra[i]-exported[i]),0,1);
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public async Task StraightenKeepsAnOddSizedCenterImpulseSymmetricAtPixelCenters()
    {
        var rgba=new byte[9*9*4];for(var i=3;i<rgba.Length;i+=4)rgba[i]=255;
        var center=(4*9+4)*4;rgba[center]=rgba[center+1]=rgba[center+2]=255;
        var path=Path.Combine(_folder,"impulse.png");using(var image=TestImages.FromPixels(rgba,9,9,StorageType.Char,PixelMapping.RGBA))image.Write(path,MagickFormat.Png);
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var frame=await session.RenderAsync([ImageEdit.Straighten(new(45,false))],Token);Assert.Equal(new ImagePixelSize(13,13),frame.ImageSize);
        byte Sample(int x,int y)=>frame.Bgra[(y*13+x)*4];
        Assert.True(Sample(6,6)>100);
        for(var offset=1;offset<=3;offset++)
        {
            Assert.InRange(Math.Abs(Sample(6-offset,6)-Sample(6+offset,6)),0,2);
            Assert.InRange(Math.Abs(Sample(6,6-offset)-Sample(6,6+offset)),0,2);
        }
    }
}
