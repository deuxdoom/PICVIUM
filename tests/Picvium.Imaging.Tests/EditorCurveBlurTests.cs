using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

public sealed class EditorCurveBlurTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-curve-blur-").FullName;
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    public void Dispose()=>Directory.Delete(_folder,true);
    private string Source(ushort[] rgba,uint width)
    {
        var path=Path.Combine(_folder,"source.png");
        using var image=TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(),width,(uint)(rgba.Length/4/width),StorageType.Short,PixelMapping.RGBA);
        image.Depth=16;image.Write(path,MagickFormat.Png);
        using var check=new MagickImage(path);Assert.Equal(16U,check.Depth);return path;
    }

    [Fact]
    public async Task CurveLutKeepsQ16AlphaAndMatchesPreviewAndRealExport()
    {
        ushort[] rgba=[12345,30123,54321,32767, 23011,44009,9001,65535, 137,721,1901,0];
        var path=Source(rgba,3);var hash=SHA256.HashData(File.ReadAllBytes(path));
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var basis=await session.RenderAsync([],Token);Assert.Equal(basis.Bgra,(await session.RenderAsync([ImageEdit.ToneCurve(new())],Token)).Bgra);
        var settings=new CurveSettings{Points=[new(0,0),new(.5,.25),new(1,1)]};var edit=ImageEdit.ToneCurve(settings);
        var live=await ImageEditorSession.PreviewEditAsync(basis,edit,Token);var full=await session.RenderAsync([edit],Token);
        var output=Path.Combine(_folder,"curve.png");await session.SaveAsync([edit],output,ImageEncoder.ForExtension("png")!,0,Token);
        using var saved=new MagickImage(output);Assert.Equal(16U,saved.Depth);using var pixels=saved.GetPixels();var values=pixels.ToShortArray(PixelMapping.RGBA)!;
        for(var i=0;i<rgba.Length;i+=4)
        {
            Assert.Equal(rgba[i+3],values[i+3]);if(rgba[i+3]==0)continue;
            for(var c=0;c<3;c++)
            {
                var input=rgba[i+c]/65535.0;
                var expected=input<=.5?input*.5:.25+(input-.5)*1.5;
                Assert.InRange(Math.Abs(values[i+c]-(int)Math.Round(expected*65535)),0,1);
                Assert.InRange(Math.Abs(live.Bgra[i+c]-full.Bgra[i+c]),0,2);
            }
        }
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public async Task GaussianUsesVisibleColorsAcrossTransparentEdgesAndZeroIsExact()
    {
        var rgba=new ushort[33*4];
        for(var x=0;x<33;x++){rgba[x*4]=65535;if(x==16){rgba[x*4]=rgba[x*4+1]=rgba[x*4+2]=54321;rgba[x*4+3]=65535;}}
        var path=Source(rgba,33);var hash=SHA256.HashData(File.ReadAllBytes(path));
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var before=await session.RenderAsync([],Token);Assert.Equal(before.Bgra,(await session.RenderAsync([ImageEdit.Blur(new())],Token)).Bgra);
        var edit=ImageEdit.Blur(new(1));var frame=await session.RenderAsync([edit],Token);
        Assert.InRange(frame.Bgra[16*4+3],70,140);Assert.InRange(frame.Bgra[15*4+3],30,100);
        for(var i=0;i<frame.Bgra.Length;i+=4)if(frame.Bgra[i+3]>0)
            for(var c=0;c<3;c++)Assert.InRange(frame.Bgra[i+c],211,212);
        var output=Path.Combine(_folder,"blur.png");await session.SaveAsync([edit],output,ImageEncoder.ForExtension("png")!,0,Token);
        using var saved=new MagickImage(output);Assert.Equal(16U,saved.Depth);using var pixels=saved.GetPixels();var values=pixels.ToShortArray(PixelMapping.RGBA)!;
        Assert.InRange(values[16*4+3],20000,33000);Assert.InRange(values[15*4+3],10000,22000);
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>session.RenderAsync([edit],cancel.Token));
    }
}
