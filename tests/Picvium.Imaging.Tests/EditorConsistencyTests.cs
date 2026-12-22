using System.Security.Cryptography;
using ImageMagick;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Tests;

public sealed class EditorConsistencyTests : IDisposable
{
    private readonly string _folder=Directory.CreateTempSubdirectory("picvium-consistency-").FullName;
    private static CancellationToken Token=>TestContext.Current.CancellationToken;
    public void Dispose()=>Directory.Delete(_folder,true);

    [Fact]
    public async Task SourcePathComparisonUsesTheOperatingSystemPolicyAndNormalizesRelativeParts()
    {
        var path=Path.Combine(_folder,"CaseSource.bmp");File.Copy(TestImages.FixturePath("pillow.bmp"),path);
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);
        Assert.True(session.IsOriginalPath(Path.Combine(_folder,".","CaseSource.bmp")));
        Assert.Equal(OperatingSystem.IsWindows(),session.IsOriginalPath(Path.Combine(_folder,"casesource.bmp")));
        Assert.False(session.IsOriginalPath(Path.Combine(_folder,"CaseSource-copy.bmp")));
    }

    [Fact]
    public async Task UncroppedRotatedDraftIsBoundedAfterGeometryAndRetainsTheRealOutputSize()
    {
        var path=Path.Combine(_folder,"wide.png");using(var image=TestImages.Quadrants(2000,1800))image.Write(path,MagickFormat.Png);
        await using var session=await ImageEditorSession.CreateAsync(path,null,Token);var basis=await session.RenderAsync([],Token);
        var edit=ImageEdit.Straighten(new(45,false));var preview=await ImageEditorSession.PreviewEditAsync(basis,edit,Token);
        Assert.Equal(edit.SizeAfter(new(2000,1800)),preview.ImageSize);
        Assert.Equal(ImageEditorSession.PreviewEdge,Math.Max(preview.PixelSize.Width,preview.PixelSize.Height));
        Assert.Equal(preview.PixelSize.PixelCount*4,preview.Bgra.LongLength);
    }

    [Theory]
    [InlineData("jpg")][InlineData("png")]
    public async Task EditedExifDimensionsMatchTheOutputAndTheOldEmbeddedThumbnailIsRemoved(string extension)
    {
        var source=Path.Combine(_folder,"source.jpg");
        using(var image=TestImages.Quadrants(64,48))
        using(var thumbnail=TestImages.Solid(0,255,0,16,12))
        {
            // Inject APP1 directly: reserializing through the engine can discard the test's stale IFD1 itself.
            var exif=ExifWithThumbnail(thumbnail.ToByteArray(MagickFormat.Jpeg));var jpeg=image.ToByteArray(MagickFormat.Jpeg);
            using var stream=File.Create(source);stream.Write(jpeg.AsSpan(0,2));
            stream.Write(new byte[]{255,225,(byte)((exif.Length+2)>>8),(byte)(exif.Length+2)});
            stream.Write(exif);stream.Write(jpeg.AsSpan(2));
        }
        using(var original=new MagickImage(source))
        {using var thumbnail=original.GetExifProfile()!.CreateThumbnail();Assert.NotNull(thumbnail);Assert.Equal(16U,thumbnail.Width);}
        var hash=SHA256.HashData(File.ReadAllBytes(source));await using var session=await ImageEditorSession.CreateAsync(source,null,Token);
        var basis=await session.RenderAsync([],Token);Assert.Equal(new ImagePixelSize(48,64),basis.ImageSize);
        var output=Path.Combine(_folder,"edited."+extension);
        await session.SaveAsync([ImageEdit.RotateRight,ImageEdit.Resize(new(12,8))],output,ImageEncoder.ForExtension(extension)!,95,Token);
        using var saved=new MagickImage(output);Assert.Equal(12U,saved.Width);Assert.Equal(8U,saved.Height);
        var metadata=saved.GetExifProfile()!;Assert.NotNull(metadata);
        Assert.Equal((ushort)1,metadata.GetValue(ExifTag.Orientation)!.Value);
        Assert.Equal(12U,(uint)metadata.GetValue(ExifTag.PixelXDimension)!.Value);Assert.Equal(8U,(uint)metadata.GetValue(ExifTag.PixelYDimension)!.Value);
        Assert.Equal(12U,(uint)metadata.GetValue(ExifTag.ImageWidth)!.Value);Assert.Equal(8U,(uint)metadata.GetValue(ExifTag.ImageLength)!.Value);
        Assert.Equal("Retained artist",metadata.GetValue(ExifTag.Artist)!.Value);
        using var stale=metadata.CreateThumbnail();Assert.Null(stale);Assert.Equal(0U,metadata.ThumbnailLength);
        Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(source)));
    }

    // Independent TIFF/EXIF layout with a deliberately stale JPEG IFD1 thumbnail.
    private static byte[] ExifWithThumbnail(byte[] jpeg)
    {
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream);
        writer.Write(new byte[]{69,120,105,102,0,0,73,73});writer.Write((ushort)42);writer.Write(8U);
        void Tag(ushort tag,ushort type,uint value,uint count=1){writer.Write(tag);writer.Write(type);writer.Write(count);writer.Write(value);}
        writer.Write((ushort)5);Tag(256,4,64);Tag(257,4,48);Tag(274,3,6);Tag(315,2,(uint)(170+jpeg.Length),16);Tag(34665,4,74);writer.Write(104U);
        writer.Write((ushort)2);Tag(40962,4,64);Tag(40963,4,48);writer.Write(0U);
        writer.Write((ushort)5);Tag(256,4,16);Tag(257,4,12);Tag(259,3,6);Tag(513,4,170);Tag(514,4,(uint)jpeg.Length);writer.Write(0U);writer.Write(jpeg);
        writer.Write(System.Text.Encoding.ASCII.GetBytes("Retained artist\0"));
        return stream.ToArray();
    }
}
