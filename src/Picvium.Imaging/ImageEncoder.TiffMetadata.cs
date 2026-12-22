using ImageMagick;

namespace Picvium.Imaging;

public static partial class ImageEncoder
{
    // TIFF's native writer uses artifacts for these IFD0 fields; merely retaining an EXIF profile loses them.
    // ICC/XMP/IPTC are written as profiles. Unsupported EXIF subdirectories are not claimed as preserved.
    private static void PrepareTiffMetadata(MagickImage image)
    {
        var profile=image.GetExifProfile();
        void Copy(string artifact,ExifTag<string> tag)
        {
            var value=profile?.GetValue(tag)?.Value ?? image.GetAttribute(artifact);
            if(!string.IsNullOrEmpty(value)) image.SetArtifact(artifact,value);
        }
        Copy("tiff:artist",ExifTag.Artist); Copy("tiff:copyright",ExifTag.Copyright); Copy("tiff:make",ExifTag.Make);
        Copy("tiff:model",ExifTag.Model); Copy("tiff:software",ExifTag.Software); Copy("tiff:timestamp",ExifTag.DateTime);
        Copy("tiff:document",ExifTag.DocumentName); Copy("tiff:hostcomputer",ExifTag.HostComputer);
        if(profile?.GetValue(ExifTag.ImageDescription)?.Value is { Length: > 0 } description) image.SetAttribute("comment",description);
    }
}
