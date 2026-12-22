using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class DecorationTests : IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("picvium-decorations-").FullName;
    public void Dispose()=>Directory.Delete(_root,true);
    [Fact]
    public async Task DecorationRecipePreviewAndQ16ExportHaveIdenticalPixelsAndUndoRestoresGeometry()
    {
        var token=TestContext.Current.CancellationToken; var source=Path.Combine(_root,"source.png");
        using(var image=TestImages.Quadrants(120,80))
        { image.Depth=16; ImageEncoder.Write(image,source,ImageEncoder.ForExtension("png")!,0,token); }
        var hash=SHA256.HashData(File.ReadAllBytes(source));
        ImageEdit[] steps=[ImageEdit.Annotate(new() { Kind=AnnotationKind.Rectangle,X=10,Y=10,EndX=40,EndY=30,Filled=true,Color="#FFFF00",StrokeWidth=1 }),ImageEdit.Canvas(new(new(140,100),4,"#00000000")),ImageEdit.Border(new(3,"#FFFFFF"))];
        var restored=EditRecipe.Parse(new EditRecipe { Steps=steps }.Serialize()).Steps;
        await using var session=await ImageEditorSession.CreateAsync(source,null,token); var preview=await session.RenderAsync(restored,token);
        Assert.Equal(new ImagePixelSize(146,106),preview.ImageSize);
        var target=Path.Combine(_root,"out.png"); await session.SaveAsync(restored,target,ImageEncoder.ForExtension("png")!,0,token);
        using var actual=ImageDecoder.Decode(target,token); var exported=TestImages.CopyOut(actual);
        Assert.Equal(preview.Bgra.Length,exported.Length);
        for(var i=0;i<exported.Length;i++) Assert.InRange(Math.Abs(preview.Bgra[i]-exported[i]),0,i%4==3 ? 0 : 1);
        Assert.Equal(16U,actual.SourceInfo.ChannelDepth);
        var history=new EditHistory(); foreach(var step in restored) history.Apply(step); history.Undo(); Assert.Equal(new ImagePixelSize(140,100),history.SizeAfter(new(120,80))); history.Undo(); Assert.Equal(new ImagePixelSize(120,80),history.SizeAfter(new(120,80)));
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
    }
    [Theory]
    [InlineData(AnnotationFont.Latin,"Picvium")]
    [InlineData(AnnotationFont.Korean,"사진")]
    [InlineData(AnnotationFont.Japanese,"写真")]
    [InlineData(AnnotationFont.SimplifiedChinese,"图像")]
    [InlineData(AnnotationFont.TraditionalChinese,"圖像")]
    [InlineData(AnnotationFont.Korean,"café")]
    [InlineData(AnnotationFont.Latin,"Фото")]
    public void TextAndWatermarksAreDrawnInEveryAnnotationLanguage(AnnotationFont font,string text)
    {
        using var image=TestImages.Solid(0,0,0,400,200); var token=TestContext.Current.CancellationToken;
        ImageEncoder.Apply(image,ImageEdit.Annotate(new() { Text=text,Font=font,FontSize=30,X=20,Y=20,Color="#FFFFFF" }),token);
        ImageEncoder.Apply(image,ImageEdit.Watermark(new() { Text=text,Font=font,Position=8,SizePercent=15,Opacity=100 }),token);
        using var pixels=image.GetPixels(); var bytes=pixels.ToByteArray(PixelMapping.RGB)!;
        Assert.Contains(bytes,b=>b>200); Assert.Equal(0,bytes[0]);
    }
}
