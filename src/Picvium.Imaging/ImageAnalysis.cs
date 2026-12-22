using System.Runtime.InteropServices;
using Picvium.Core.Editing;

namespace Picvium.Imaging;

public static class ImageAnalysis
{
    public static RgbHistogram Histogram(string source, int page, CancellationToken token)
    {
        using var decoded=ImageDecoder.Decode(source,token,page:page); using var image=decoded.Detach();
        if (Math.Max(image.Width,image.Height)>1600) image.Thumbnail(1600,1600);
        var pixels=new byte[checked((int)(image.Width*image.Height)*4)]; var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
        try { PixelExport.CopyBgra(image,pin.AddrOfPinnedObject(),(int)image.Width*4,token); } finally { pin.Free(); }
        return RgbHistogram.Compute(pixels,token);
    }
}
