using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;

namespace Picvium.Imaging.Tests;

public sealed class EditorToneTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-tone-").FullName;
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    public void Dispose()=>Directory.Delete(_folder,true);

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task TonePreviewHistoryAndSixteenBitExportPreserveAlphaAndOriginal(bool vibrance)
    {
        ushort[] rgba=[12345,30123,54321,32767, 23011,44009,9001,65535, 137,721,1901,0];
        var path=Path.Combine(_folder,"source.png");
        using(var image=TestImages.FromPixels(MemoryMarshal.AsBytes(rgba.AsSpan()).ToArray(),3,1,StorageType.Short,PixelMapping.RGBA))
        {image.Depth=16;image.Write(path,MagickFormat.Png);}
        var hash=SHA256.HashData(File.ReadAllBytes(path));
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        var basis=await session.RenderAsync([],Token);
        var neutral=vibrance?ImageEdit.Vibrance(new()):ImageEdit.Levels(new());
        Assert.Equal(basis.Bgra,(await session.RenderAsync([neutral],Token)).Bgra);
        var edit=vibrance?ImageEdit.Vibrance(new(70)):ImageEdit.Levels(new(20,220,1.2));
        var preview=await ImageEditorSession.PreviewEditAsync(basis,edit,Token);
        var committed=await session.RenderAsync([edit],Token);Assert.NotEqual(basis.Bgra,committed.Bgra);
        var output=Path.Combine(_folder,"out.png");await session.SaveAsync([edit],output,ImageEncoder.ForExtension("png")!,0,Token);
        using var saved=new MagickImage(output);Assert.Equal(16U,saved.Depth);
        using var pixels=saved.GetPixels();var values=pixels.ToShortArray(PixelMapping.RGBA)!;
        for(var i=0;i<rgba.Length;i+=4)
        {
            Assert.Equal(rgba[i+3],values[i+3]);if(rgba[i+3]==0)continue;
            var expected=vibrance ? edit.AdaptiveSaturation!.Apply(rgba[i]/65535.0,rgba[i+1]/65535.0,rgba[i+2]/65535.0)
                : (edit.InputLevels!.Apply(rgba[i]/65535.0),edit.InputLevels.Apply(rgba[i+1]/65535.0),edit.InputLevels.Apply(rgba[i+2]/65535.0));
            double[] channels=[expected.Item1,expected.Item2,expected.Item3];
            for(var c=0;c<3;c++)Assert.InRange(Math.Abs(values[i+c]-(int)Math.Round(channels[c]*65535)),0,1);
            for(var c=0;c<4;c++)Assert.InRange(Math.Abs(preview.Bgra[i+c]-committed.Bgra[i+c]),0,2);
        }
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
    }
}
