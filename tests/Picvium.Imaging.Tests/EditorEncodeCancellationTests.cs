using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

public sealed class EditorEncodeCancellationTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-encode-cancel-").FullName;
    public void Dispose()=>Directory.Delete(_folder,true);

    [Fact]
    public async Task CancellationDuringActualEncodingLeavesTheExistingFileIntactAndDeletesThePartialFile()
    {
        var target=Path.Combine(_folder,"protected.png");byte[] original=[1,3,5,7,11,13];File.WriteAllBytes(target,original);
        using var image=TestImages.Quadrants(1024,1024);image.Depth=16;
        ImageEncoder.Apply(image,ImageEdit.FilmGrain(new(60)),TestContext.Current.CancellationToken);
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var nativeWriteReached=false;
        image.Progress+=(_,_)=>{nativeWriteReached=true;cancellation.Cancel();};
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Task.Run(()=>
            ImageEncoder.Write(image,target,ImageEncoder.ForExtension("png")!,0,cancellation.Token),TestContext.Current.CancellationToken));
        Assert.True(nativeWriteReached);Assert.Equal(original,File.ReadAllBytes(target));
        Assert.Empty(Directory.EnumerateFiles(_folder,".picvium-*.tmp"));
        using var next=TestImages.Solid(90,120,180,3,3);
        ImageEncoder.Write(next,Path.Combine(_folder,"next.png"),ImageEncoder.ForExtension("png")!,0,TestContext.Current.CancellationToken);
    }
}
