using System.IO.Compression;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class SvgRegionTests : IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("picvium-svg-region-").FullName;
    public void Dispose()=>Directory.Delete(_root,true);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VisibleRegionRendersFineVectorStripesWithoutAllocatingHugeCanvas(bool compressed)
    {
        var text="<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100' viewBox='0 0 100 100'><rect width='100%' height='100%' fill='white'/><path d='M50 0V100' stroke='black' stroke-width='.05'/></svg>";
        var path=Path.Combine(_root,compressed ? "fine.svgz" : "fine.svg"); var bytes=System.Text.Encoding.UTF8.GetBytes(text);
        if(compressed) { using var file=File.Create(path); using var gzip=new GZipStream(file,CompressionLevel.SmallestSize); gzip.Write(bytes); } else File.WriteAllBytes(path,bytes);
        using var detail=ImageDecoder.DecodeSvgRegion(path,new(20000,20000,9900,5000,200,200),TestContext.Current.CancellationToken);
        Assert.Equal(new ImagePixelSize(200,200),detail.Size); var pixels=TestImages.CopyOut(detail);
        Assert.True(pixels[(100*200+100)*4]<20); Assert.True(pixels[(100*200+70)*4]>240);
        Assert.Throws<ArgumentOutOfRangeException>(()=>ImageDecoder.DecodeSvgRegion(path,new(20000,20000,0,0,5000,100),TestContext.Current.CancellationToken));
    }
}
