using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class EncodingOptionsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("picvium-encoding-options-").FullName;
    public void Dispose() => Directory.Delete(_directory, true);
    [Fact]
    public async Task JpegXlActuallyEncodesAndPreservesLosslessColorsAtQualityOneHundred()
    {
        var source = TestImages.FixturePath("pillow.bmp"); var target = Path.Combine(_directory, "image.jxl");
        await ImageEncoder.SaveAsync(source, null, [], target, ImageEncoder.ForExtension("jxl")!, 100, TestContext.Current.CancellationToken);
        using var decoded = ImageDecoder.Decode(target, TestContext.Current.CancellationToken);
        Assert.Equal(ImageFileFormat.JpegXl, decoded.Format); TestImages.AssertQuadrants(decoded, 0);
    }
    [Fact]
    public async Task JpegXlLosslessRoundTripKeepsActualSixteenBitRgbAndAlpha()
    {
        var token=TestContext.Current.CancellationToken; var source=Path.Combine(_directory,"alpha16.png"); var target=Path.Combine(_directory,"alpha16.jxl");
        ushort[] samples=[12345,23456,34567,31001,62001,45001,11001,65535,1,2,3,0,65534,50123,40001,10001];
        var bytes=new byte[samples.Length*2]; Buffer.BlockCopy(samples,0,bytes,0,bytes.Length);
        using(var image=TestImages.FromPixels(bytes,2,2,StorageType.Short,PixelMapping.RGBA))
        { image.Depth=16; ImageEncoder.Write(image,source,ImageEncoder.ForExtension("png")!,0,token); }
        await ImageEncoder.SaveAsync(source,null,[],target,ImageEncoder.ForExtension("jxl")!,100,token);
        using var original=ImageDecoder.Decode(source,token); using var restored=ImageDecoder.Decode(target,token);
        using var a=original.Detach(); using var b=restored.Detach(); using var ap=a.GetPixels(); using var bp=b.GetPixels();
        Assert.Equal(ap.ToShortArray(PixelMapping.RGBA),bp.ToShortArray(PixelMapping.RGBA)); Assert.True(restored.HasAlpha);
    }
    [Fact]
    public async Task PngCompressionLevelChangesEncodingSizeWithoutChangingPixels()
    {
        var token=TestContext.Current.CancellationToken; var source=TestImages.FixturePath("pillow.bmp");
        var none=Path.Combine(_directory,"none.png"); var compressed=Path.Combine(_directory,"compressed.png");
        await ImageEncoder.SaveAsync(source,null,[],none,ImageEncoder.ForExtension("png")!,0,token,options:new() { PngCompression=0 });
        await ImageEncoder.SaveAsync(source,null,[],compressed,ImageEncoder.ForExtension("png")!,0,token,options:new() { PngCompression=9 });
        Assert.True(new FileInfo(none).Length>new FileInfo(compressed).Length);
        using var a=ImageDecoder.Decode(none,token); using var b=ImageDecoder.Decode(compressed,token); Assert.Equal(TestImages.CopyOut(a),TestImages.CopyOut(b));
    }
    [Fact]
    public async Task JpegWritesRequestedProgressiveSamplingAndMetadataPolicy()
    {
        var source = TestImages.FixturePath("metadata-independent.jpg"); var target = Path.Combine(_directory, "image.jpg");
        await ImageEncoder.SaveAsync(source, null, [], target, ImageEncoder.ForExtension("jpg")!, 90, TestContext.Current.CancellationToken,
            options: new() { JpegProgressive = true, JpegSubsampling = 1, PreserveMetadata = false });
        using var decoded = new MagickImage(target);
        Assert.Null(decoded.GetExifProfile()); Assert.NotEqual(Interlace.NoInterlace, decoded.Interlace);
        Assert.Equal("1x1,1x1,1x1", decoded.GetAttribute("jpeg:sampling-factor"));
    }
    [Theory]
    [InlineData("gif")]
    [InlineData("webp")]
    [InlineData("png")]
    public async Task AnimationExportRetainsFramesTimingLoopAndCanvas(string extension)
    {
        var source = TestImages.FixturePath("pillow-anim.gif"); var target = Path.Combine(_directory, "animation." + extension);
        using var before = AnimationDecoder.Decode(source, TestContext.Current.CancellationToken)!;
        await ImageEncoder.SaveAnimationAsync(source, target, ImageEncoder.ForExtension(extension)!, 100, new() { PreserveAnimation = true }, TestContext.Current.CancellationToken);
        using var after = AnimationDecoder.Decode(target, TestContext.Current.CancellationToken)!;
        Assert.NotNull(after); Assert.Equal(before.FrameCount, after.FrameCount); Assert.Equal(before.Size, after.Size); Assert.Equal(before.PlayCount, after.PlayCount);
        Assert.Equal(before.Delays, after.Delays);
        Assert.Equal(AnimationPixels(before, 0), AnimationPixels(after, 0)); Assert.Equal(AnimationPixels(before, before.FrameCount - 1), AnimationPixels(after, after.FrameCount - 1));
    }
    private static byte[] AnimationPixels(DecodedAnimation animation, int index)
    {
        var bytes = new byte[(int)animation.Size.PixelCount * 4]; var pin = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { animation.CopyFrameTo(index, pin.AddrOfPinnedObject(), animation.Size.Width * 4); return bytes; }
        finally { pin.Free(); }
    }
    [Theory]
    [InlineData("anim-partial.gif","gif")][InlineData("anim-partial.gif","webp")][InlineData("anim-partial.gif","png")]
    [InlineData("anim-blend.png","png")][InlineData("anim-blend.png","webp")][InlineData("anim-alpha.webp","webp")]
    public async Task AnimationEncodingPreservesComposedAlphaDisposalFramesAndFiniteLoop(string fixture,string extension)
    {
        var token=TestContext.Current.CancellationToken; var source=TestImages.FixturePath(fixture); var target=Path.Combine(_directory,"export."+extension);
        using var before=AnimationDecoder.Decode(source,token)!;
        await ImageEncoder.SaveAnimationAsync(source,target,ImageEncoder.ForExtension(extension)!,100,new() { PreserveAnimation=true },token);
        using var after=AnimationDecoder.Decode(target,token)!; Assert.Equal(before.FrameCount,after.FrameCount); Assert.Equal(before.PlayCount,after.PlayCount); Assert.Equal(before.Delays,after.Delays);
        for(var frame=0;frame<before.FrameCount;frame++)
        {
            var expected=before.ReadFrame(frame,token); var actual=after.ReadFrame(frame,token);
            for(var i=0;i<expected.Length;i+=4) { Assert.Equal(expected[i+3],actual[i+3]); if(expected[i+3]!=0) Assert.Equal(expected.AsSpan(i,3).ToArray(),actual.AsSpan(i,3).ToArray()); }
        }
    }
}
