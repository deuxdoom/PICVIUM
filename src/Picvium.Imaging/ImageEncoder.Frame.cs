using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

public static partial class ImageEncoder
{
    public static Task SaveAnimationFrameAsync(string source,int frame,string target,SaveFormatInfo format,int quality,ImageSaveOptions options,CancellationToken token)
        => Task.Run(() =>
        {
            using var animation=AnimationDecoder.Open(source,token) ?? throw new InvalidDataException("The source is not animated.");
            using var image=AnimationFrame(animation,frame,token); Write(image,target,format,quality,token,options:options with { PreserveAnimation=false });
        },token);
}
