using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ImageMagick;
using Picvium.Imaging;

namespace Picvium.App.Tests;

public sealed class FastDecodeAuditTests : IDisposable
{
    private readonly string _root=Directory.CreateTempSubdirectory("picvium-fast-decode-").FullName;
    public void Dispose()=>Directory.Delete(_root,true);
    [Fact]
    public Task MeasureExistingSkiaDecoderAgainstCanonicalOrientationColorAndAlpha() => ViewerUi.Run(async()=>
    {
        var token=TestContext.Current.CancellationToken; var inputs=new List<string>();
        await Task.Run(()=>
        {
            var bytes=new byte[2048*1536*4];
            for(var y=0;y<1536;y++) for(var x=0;x<2048;x++) { var i=(y*2048+x)*4; bytes[i]=(byte)(x/8); bytes[i+1]=(byte)(y/6); bytes[i+2]=(byte)((x+y)/14); bytes[i+3]=(byte)(x%256); }
            foreach(var (name,profile,cmyk) in new[]{("rgb.jpg",false,false),("rgb.png",false,false),("rgb.webp",false,false),("adobe.png",true,false),("cmyk.jpg",false,true)})
            {
                using var image=new MagickImage(bytes,new PixelReadSettings(2048,1536,StorageType.Char,PixelMapping.RGBA));
                image.Depth=8; if(name.EndsWith("jpg",StringComparison.Ordinal)) { image.BackgroundColor=MagickColors.White; image.Alpha(AlphaAction.Remove); }
                if(profile) image.SetProfile(ColorProfiles.AdobeRGB1998);
                if(cmyk) { image.ColorSpace=ColorSpace.CMYK; image.SetProfile(ColorProfiles.USWebCoatedSWOP); }
                var path=Path.Combine(_root,name); image.Write(path,name.EndsWith("jpg",StringComparison.Ordinal) ? MagickFormat.Jpeg : name.EndsWith("png",StringComparison.Ordinal) ? MagickFormat.Png : MagickFormat.WebP); inputs.Add(path);
            }
        },token);
        inputs.AddRange(Enumerable.Range(1,8).Select(i=>ViewerUi.Fixture($"orient-{i}.jpg")));
        var report=new List<object>();
        foreach(var path in inputs)
        {
            var hash=SHA256.HashData(File.ReadAllBytes(path)); var source=path;
            report.Add(await Task.Run(()=>
            {
                var watch=Stopwatch.StartNew(); byte[] canonical; PixelSize expected; var nativeTimes=new List<double>();
                for(var run=0;run<3;run++)
                {
                    watch.Restart(); using var decoded=ImageDecoder.DecodeThumbnail(source,800,token); var pixels=new byte[checked((int)decoded.Size.PixelCount*4)]; var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
                    try { decoded.CopyBgraTo(pin.AddrOfPinnedObject(),decoded.Size.Width*4,token); } finally { pin.Free(); } nativeTimes.Add(watch.Elapsed.TotalMilliseconds);
                }
                using(var decoded=ImageDecoder.DecodeThumbnail(source,800,token))
                { expected=new(decoded.Size.Width,decoded.Size.Height); canonical=new byte[checked((int)decoded.Size.PixelCount*4)]; var pin=GCHandle.Alloc(canonical,GCHandleType.Pinned); try { decoded.CopyBgraTo(pin.AddrOfPinnedObject(),decoded.Size.Width*4,token); } finally { pin.Free(); } }
                try
                {
                    var skiaTimes=new List<double>(); Bitmap? bitmap=null;
                    try
                    {
                        // Use the upright canonical dimensions only as a target; the decoder must handle the encoded orientation itself.
                        for(var run=0;run<3;run++) { bitmap?.Dispose(); using var stream=File.OpenRead(source); watch.Restart(); bitmap=Bitmap.DecodeToWidth(stream,Math.Min(800,expected.Width),BitmapInterpolationMode.HighQuality); skiaTimes.Add(watch.Elapsed.TotalMilliseconds); }
                        using var converted=new WriteableBitmap(bitmap!.PixelSize,new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Unpremul);
                        using(var buffer=converted.Lock()) bitmap.CopyPixels(buffer);
                        var actual=new byte[bitmap.PixelSize.Width*bitmap.PixelSize.Height*4]; var pin=GCHandle.Alloc(actual,GCHandleType.Pinned);
                        try { converted.CopyPixels(new Avalonia.PixelRect(converted.PixelSize),pin.AddrOfPinnedObject(),actual.Length,converted.PixelSize.Width*4); } finally { pin.Free(); }
                        var sameSize=expected==bitmap.PixelSize; long difference=0; var maximum=0; var samples=0;
                        if(sameSize) for(var i=0;i<actual.Length;i+=Math.Max(4,(actual.Length/16384/4)*4))
                            for(var c=0;c<4;c++) { var delta=Math.Abs(actual[i+c]-canonical[i+c]); difference+=delta; maximum=Math.Max(maximum,delta); samples++; }
                        return (object)new { File=Path.GetFileName(source),Canonical=expected,Skia=bitmap.PixelSize,SameSize=sameSize,MaximumByteDifference=maximum,MeanByteDifference=samples==0 ? (double?)null : (double)difference/samples,CanonicalMedianMs=nativeTimes.Order().ElementAt(1),SkiaMedianMs=skiaTimes.Order().ElementAt(1),Error=(string?)null };
                    }
                    finally { bitmap?.Dispose(); }
                }
                catch(Exception ex) { return (object)new { File=Path.GetFileName(source),Canonical=expected,CanonicalMedianMs=nativeTimes.Order().ElementAt(1),Error=ex.GetType().Name+": "+ex.Message }; }
            },token));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
        }
        Assert.Equal(13,report.Count);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(),"p2-fast-decode-audit.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions { WriteIndented=true }),token);
        return 0;
    });
}
