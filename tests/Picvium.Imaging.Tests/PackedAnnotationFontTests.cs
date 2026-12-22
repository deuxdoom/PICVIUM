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

    [Theory]
    [InlineData(100)]
    [InlineData(4096)]
    public void DamagedCacheFileIsReplacedByTheBundledFont(int damagedLength)
    {
        var root=Directory.CreateTempSubdirectory("picvium-packed-font-").FullName; string? resolved=null;
        try
        {
            var token=TestContext.Current.CancellationToken; var bytes=RandomNumberGenerator.GetBytes(4096);
            string Packed(string name)
            {
                var source=Path.Combine(root,name);
                using(var file=File.Create(source+".br")) using(var compressed=new BrotliStream(file,CompressionLevel.Fastest)) compressed.Write(bytes);
                return source;
            }
            resolved=AnnotationFonts.Resolve(Packed("first.otf"),token);
            File.WriteAllBytes(resolved,new byte[damagedLength]);
            // Another source path skips the in-memory result, as a new process does.
            Assert.Equal(resolved,AnnotationFonts.Resolve(Packed("second.otf"),token));
            Assert.Equal(bytes,File.ReadAllBytes(resolved));
        }
        finally { if(resolved is not null) File.Delete(resolved); Directory.Delete(root,true); }
    }
}
