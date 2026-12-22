using System.Buffers.Binary;
using Picvium.Core.Imaging;
using Picvium.Core.Viewing;

namespace Picvium.Imaging.Tests;

public sealed class StreamingAnimationTests : IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("picvium-stream-").FullName;
    public void Dispose()=>Directory.Delete(_root,true);
    [Theory]
    [InlineData("anim-dispose.gif")]
    [InlineData("anim-partial.gif")]
    [InlineData("anim-blend.png")]
    [InlineData("anim-alpha.webp")]
    [InlineData("anim-sequence.ani")]
    public void StreamingCompositionMatchesEagerForSequentialBackwardAndRandomSeeks(string name)
    {
        var token=TestContext.Current.CancellationToken; var path=TestImages.FixturePath(name);
        using var eager=AnimationDecoder.Decode(path,token)!; using var stream=AnimationDecoder.Open(path,token,preferStreaming:true)!;
        Assert.True(stream.IsStreaming); Assert.Equal(eager.Delays,stream.Delays); Assert.Equal(eager.PlayCount,stream.PlayCount);
        foreach(var index in Enumerable.Range(0,eager.FrameCount).Concat(new[]{0,eager.FrameCount-1,1,0})) Assert.Equal(eager.ReadFrame(index,token),stream.ReadFrame(index,token));
        Assert.ThrowsAny<OperationCanceledException>(()=>stream.ReadFrame(0,new(true)));
        stream.Dispose(); Assert.Throws<ObjectDisposedException>(()=>stream.ReadFrame(0,token));
    }
    [Fact]
    public void MoreThan512MiBOfComposedFramesOpensWithoutAllocatingAllFrames()
    {
        // Tiny LZW data on a large logical canvas: 4 MiB per composed frame ×129 >512 MiB.
        var original=File.ReadAllBytes(TestImages.FixturePath("anim-partial.gif"));
        var container=Animation.GifDemuxer.Read(original)!;
        using var output=new MemoryStream(); var header=original.AsSpan(0,13+((original[10]&0x80)!=0 ? 3<<((original[10]&7)+1) : 0)).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6),1024); BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8),1024); output.Write(header);
        var frame=container.Frames[0].Image; var offset=13+((frame[10]&0x80)!=0 ? 3<<((frame[10]&7)+1) : 0);
        for(var i=0;i<129;i++) output.Write(frame.AsSpan(offset,frame.Length-offset-1)); output.WriteByte(0x3B);
        var path=Path.Combine(_root,"large.gif"); File.WriteAllBytes(path,output.ToArray());
        using var stream=AnimationDecoder.Open(path,TestContext.Current.CancellationToken)!;
        Assert.True(stream.IsStreaming); Assert.Equal(129,stream.FrameCount); Assert.Equal(new ImagePixelSize(1024,1024),stream.Size);
        var pixels=stream.ReadFrame(128,TestContext.Current.CancellationToken); Assert.Equal(1024*1024*4,pixels.Length);
        Assert.Equal(new byte[]{255,0,0,255},TestImages.Rgba(pixels,1024,1,1)); Assert.Equal(0,pixels[^1]);
    }
    [Fact]
    public void SeekingResetsFinishedStateAndResumesAtSelectedFrame()
    {
        var playback=new AnimationPlayback([TimeSpan.FromMilliseconds(100),TimeSpan.FromMilliseconds(200)],1);
        Assert.True(playback.Advance()); Assert.False(playback.Advance()); Assert.True(playback.IsFinished);
        playback.Seek(0); Assert.False(playback.IsFinished); Assert.Equal(0,playback.FrameIndex); Assert.True(playback.Advance());
        Assert.Throws<ArgumentOutOfRangeException>(()=>playback.Seek(-1));
    }
}
