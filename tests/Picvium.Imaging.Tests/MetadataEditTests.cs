using System.Security.Cryptography;
using ImageMagick;

namespace Picvium.Imaging.Tests;

public sealed class MetadataEditTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("picvium-metadata-").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    public void XmpRatingAndKeywordsChangeWithoutAlteringPixelsOrExif(string extension)
    {
        var path = Path.Combine(_root, "metadata."+extension);
        using (var original = TestImages.Quadrants(64,48))
        { var exif = new ExifProfile(); exif.SetValue(ExifTag.Artist,"Retained artist"); original.SetProfile(exif); original.Write(path,extension=="jpg" ? MagickFormat.Jpeg : MagickFormat.Png); }
        using var before = ImageDecoder.Decode(path, TestContext.Current.CancellationToken); var pixels = TestImages.CopyOut(before);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        MetadataEditor.Apply(path, hash, 4, ["여행", "a & b"], TestContext.Current.CancellationToken);
        using var after = ImageDecoder.Decode(path, TestContext.Current.CancellationToken);
        Assert.Equal(pixels, TestImages.CopyOut(after)); Assert.Equal(4, after.SourceInfo.Metadata!.Descriptive!.Rating);
        Assert.Equal(new[]{"여행","a & b"}, after.SourceInfo.Metadata.Descriptive.Keywords);
        Assert.Contains(after.SourceInfo.Metadata.Descriptive.Tags, t=>t.Group=="EXIF" && t.Value=="Retained artist");
        var changed = File.ReadAllBytes(path);
        Assert.Throws<IOException>(()=>MetadataEditor.Apply(path, hash, 0, [], TestContext.Current.CancellationToken));
        Assert.Equal(changed, File.ReadAllBytes(path));
    }
    [Fact]
    public void DtdXmpIsRejectedWithoutReadingExternalResources()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE x [<!ENTITY a SYSTEM 'file:///never-read'>]><x>&a;</x>");
        Assert.Throws<System.Xml.XmlException>(()=>ImageMetadata.ReadXmp(bytes));
    }
}
