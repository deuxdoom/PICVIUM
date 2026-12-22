using System.IO.Compression;
using System.Security.Cryptography;

namespace Picvium.Imaging.Tests;

public sealed class PackedAnnotationFontTests
{
    [Fact]
    public void PackedFontsUseAnAtomicContentVerifiedNativeFileAndCancelBeforeReading()
    {
        var root=Directory.CreateTempSubdirectory("picvium-packed-font-").FullName;
        try
        {
            var token=TestContext.Current.CancellationToken; var source=Path.Combine(root,"test.otf");
            var bytes=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"fonts","Pretendard-Regular.otf"));
            using(var file=File.Create(source+".br")) using(var compressed=new BrotliStream(file,CompressionLevel.Fastest)) compressed.Write(bytes);
            var resolved=AnnotationFonts.Resolve(source,token); Assert.Equal(SHA256.HashData(bytes),SHA256.HashData(File.ReadAllBytes(resolved)));
            Assert.Equal(resolved,AnnotationFonts.Resolve(source,token)); Assert.False(File.Exists(source));
            Assert.ThrowsAny<OperationCanceledException>(()=>AnnotationFonts.Resolve(source,new(true)));
        }
        finally { Directory.Delete(root,true); }
    }
}
