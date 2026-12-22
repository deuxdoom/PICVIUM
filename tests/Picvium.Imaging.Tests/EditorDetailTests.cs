using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

public sealed class EditorDetailTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("picvium-detail-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(_folder, true);
    private string Source(ushort[] rgba, int width)
    {
        var path = Path.Combine(_folder, Guid.NewGuid()+".png");
        using var image = TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(), (uint)width, (uint)(rgba.Length/4/width), StorageType.Short, PixelMapping.RGBA);
        image.Depth=16; image.Write(path,MagickFormat.Png); return path;
    }

    [Fact]
    public async Task BlackWhiteWeightsAreActualNormalizedQ16PixelsAndKeepEveryAlpha()
    {
        ushort[] rgba=[12345,30123,54321,32767, 23011,44009,9001,65535, 137,721,1901,0];
        var path=Source(rgba,3); var hash=SHA256.HashData(File.ReadAllBytes(path));
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var basis=await session.RenderAsync([],Token);
        foreach(var weights in new[]{new BlackWhiteSettings(),new(100,0,0),new(0,100,0),new(0,0,100),new(0,0,0)})
        {
            var step=ImageEdit.BlackWhite(weights);
            var preview=await ImageEditorSession.PreviewEditAsync(basis,step,Token);
            var frame=await session.RenderAsync([step],Token);
            var output=Path.Combine(_folder,"bw.png"); await session.SaveAsync([step],output,ImageEncoder.ForExtension("png")!,0,Token);
            using var saved=new MagickImage(output); Assert.Equal(16U,saved.Depth);
            using var pixels=saved.GetPixels(); var values=pixels.ToShortArray(PixelMapping.RGBA)!;
            for(var i=0;i<rgba.Length;i+=4)
            {
                Assert.Equal(rgba[i+3],values[i+3]);
                if(rgba[i+3]==0)continue;
                var sum=weights.Red+weights.Green+weights.Blue;
                var expected=(ushort)Math.Round((rgba[i]*weights.Red+rgba[i+1]*weights.Green+rgba[i+2]*weights.Blue)/Math.Max(sum,1e-12));
                for(var channel=0;channel<3;channel++)Assert.InRange(Math.Abs(values[i+channel]-expected),0,1);
                for(var channel=0;channel<4;channel++)Assert.InRange(Math.Abs(preview.Bgra[i+channel]-frame.Bgra[i+channel]),0,1);
            }
        }
        Assert.True(session.NeedsRasterNotice); Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public async Task UnsharpChangesEdgesThresholdSuppressesNoiseAndNeutralIsExact()
    {
        var rgba=new ushort[17*5*4];
        for(var i=0;i<rgba.Length;i+=4)
        {
            var value=(ushort)(i/4%17<8 ? 20000 : 40000);
            rgba[i]=rgba[i+1]=rgba[i+2]=value; rgba[i+3]=(ushort)(i/4%17==0?0:32767);
        }
        var path=Source(rgba,17); await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var before=await session.RenderAsync([],Token);
        Assert.Equal(before.Bgra,(await session.RenderAsync([ImageEdit.Sharpen(new(0,2,0))],Token)).Bgra);
        Assert.Equal(before.Bgra,(await session.RenderAsync([ImageEdit.Sharpen(new(100,2,100))],Token)).Bgra);
        var sharpened=await session.RenderAsync([ImageEdit.Sharpen(new(100,2,0))],Token);
        Assert.True(sharpened.Bgra[7*4]<before.Bgra[7*4], $"dark {before.Bgra[7*4]} -> {sharpened.Bgra[7*4]}; light {before.Bgra[8*4]} -> {sharpened.Bgra[8*4]}");
        Assert.True(sharpened.Bgra[8*4]>before.Bgra[8*4]);
        for(var i=3;i<rgba.Length;i+=4)Assert.Equal(before.Bgra[i],sharpened.Bgra[i]);
        var output=Path.Combine(_folder,"sharp.png"); await session.SaveAsync([ImageEdit.Sharpen(new(100,2,0))],output,ImageEncoder.ForExtension("png")!,0,Token);
        using var saved=new MagickImage(output); Assert.Equal(16U,saved.Depth);
        using var pixels=saved.GetPixels(); var values=pixels.ToShortArray(PixelMapping.RGBA)!;
        Assert.All(Enumerable.Range(0,rgba.Length/4),i=>Assert.Equal(rgba[i*4+3],values[i*4+3]));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>session.RenderAsync([ImageEdit.Sharpen(new(300,10,0))],cancel.Token));
    }

    [Fact]
    public async Task ExternalModificationWithSameLengthAndTimestampCannotBeOverwrittenButSnapshotCanSaveAs()
    {
        var path=Source([10000,20000,30000,65535],1);
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        Assert.True(await session.IsOriginalUnchangedAsync(Token));
        var time=File.GetLastWriteTimeUtc(path);var changed=File.ReadAllBytes(path);changed[^1]^=1;
        await File.WriteAllBytesAsync(path,changed,Token);File.SetLastWriteTimeUtc(path,time);
        Assert.False(await session.IsOriginalUnchangedAsync(Token));
        await Assert.ThrowsAsync<EditorSourceChangedException>(()=>session.SaveAsync([],path,ImageEncoder.ForExtension("png")!,0,Token));
        Assert.Equal(changed,File.ReadAllBytes(path));
        var copy=Path.Combine(_folder,"protected.png");await session.SaveAsync([],copy,ImageEncoder.ForExtension("png")!,0,Token);
        using(var decoded=ImageDecoder.Decode(copy,Token))Assert.Equal(1,decoded.Size.Width);
        Assert.Equal(changed,File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ExpectedTargetHashIsCheckedImmediatelyBeforeReplacementAndTemporaryIsRemoved()
    {
        var path=Source([10000,20000,30000,65535],1);var bytes=File.ReadAllBytes(path);
        await Assert.ThrowsAsync<EditorSourceChangedException>(()=>ImageEncoder.SaveAsync(path,null,[],path,
            ImageEncoder.ForExtension("png")!,0,Token,new string('0',64)));
        Assert.Equal(bytes,File.ReadAllBytes(path));Assert.Empty(Directory.GetFiles(_folder,".picvium-*"));
    }

    [Theory]
    [InlineData("pillow-anim.gif")][InlineData("anim-blend.png")][InlineData("pillow-anim.webp")][InlineData("anim-sequence.ani")]
    public async Task SelectedAnimationFrameIsComposedOnceAndExportsAsOneStaticFrame(string fixture)
    {
        var path=Path.Combine(_folder,fixture);File.Copy(TestImages.FixturePath(fixture),path);
        var hash=SHA256.HashData(File.ReadAllBytes(path));
        using var animation=AnimationDecoder.Decode(path,Token)!;
        Assert.True(animation.FrameCount>1);var expected=new byte[checked((int)animation.Size.PixelCount*4)];
        CopyFrame(animation,1,expected);
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token,frameIndex:1);
        var frame=await session.RenderAsync([],Token);Assert.Equal(animation.Size,frame.ImageSize);Assert.True(session.NeedsRasterNotice);
        for(var i=0;i<expected.Length;i+=4)
        {
            Assert.Equal(expected[i+3],frame.Bgra[i+3]);if(expected[i+3]==0)continue;
            for(var c=0;c<3;c++)Assert.Equal(expected[i+c],frame.Bgra[i+c]);
        }
        var target=Path.Combine(_folder,"static.png");await session.SaveAsync([],target,ImageEncoder.ForExtension("png")!,0,Token);
        Assert.Null(AnimationDecoder.Decode(target,Token));Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
    }

    private static unsafe void CopyFrame(DecodedAnimation animation,int index,byte[] bytes)
    {fixed(byte* destination=bytes)animation.CopyFrameTo(index,(nint)destination,animation.Size.Width*4);}
}
