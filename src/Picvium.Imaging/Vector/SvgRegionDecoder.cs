using System.Globalization;
using System.Text;
using System.Xml.Linq;
using ImageMagick;
using Picvium.Core.Imaging;

namespace Picvium.Imaging.Vector;

internal static class SvgRegionDecoder
{
    internal static DecodedImage Decode(string path,PdfRenderRegion region,CancellationToken token)
    {
        region.Validate(); token.ThrowIfCancellationRequested(); ImagingEngine.EnsureInitialized();
        using var input=File.OpenRead(path); var header=new byte[ImageFormats.HeaderLength]; var length=input.ReadAtLeast(header,header.Length,false);
        var format=ImageFormats.Detect(header.AsSpan(0,length),Path.GetExtension(path),input.Length);
        if (format is not (ImageFileFormat.Svg or ImageFileFormat.Svgz)) throw new ImageDecodeException(ImageDecodeFailure.UnsupportedFormat,"An SVG region requires SVG or SVGZ.");
        var source=SvgSource.Read(input,format==ImageFileFormat.Svgz,ImageDecodeLimits.Default,token);
        var root=XElement.Parse(Encoding.UTF8.GetString(source.Bytes)); XNamespace svg="http://www.w3.org/2000/svg";
        // Keep the validated original viewport inside a clipped outer viewBox. Percentages and its own
        // preserveAspectRatio continue to resolve in the document's viewport, including letterboxing.
        var sx=(double)source.Size.Width/region.PageWidth; var sy=(double)source.Size.Height/region.PageHeight;
        var viewBox=string.Join(" ",new[]{region.X*sx,region.Y*sy,region.Width*sx,region.Height*sy}.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));
        var wrapper=new XElement(svg+"svg",new XAttribute("width",region.Width),new XAttribute("height",region.Height),new XAttribute("viewBox",viewBox),new XAttribute("preserveAspectRatio","none"),root);
        var bytes=Encoding.UTF8.GetBytes(wrapper.ToString(SaveOptions.DisableFormatting));
        var image=new MagickImage();
        void Progress(object? sender,ProgressEventArgs e)=>e.Cancel=token.IsCancellationRequested; image.Progress+=Progress;
        var complete=false;
        try
        {
            image.Read(bytes,new MagickReadSettings { Format=MagickFormat.Rsvg,Density=new Density(96),BackgroundColor=MagickColors.Transparent });
            token.ThrowIfCancellationRequested(); ImageDecoder.CheckLimits(new((int)image.Width,(int)image.Height),ImageDecodeLimits.Default);
            if (image.Width!=region.Width || image.Height!=region.Height) throw new ImageDecodeException(ImageDecodeFailure.Corrupt,"SVG region dimensions differ from the requested viewport.");
            var decoded=new DecodedImage(image,format.Value,0,1,new ImageSourceInfo(0,null,null)); complete=true; return decoded;
        }
        catch (MagickException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        finally { image.Progress-=Progress; if(!complete) image.Dispose(); }
    }
}
