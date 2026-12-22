using System.IO.Compression;

namespace Picvium.Core.Imaging;

/// <summary>Bounded original OTF or lossless Brotli OTF from the application's fonts directory.</summary>
public static class BundledFontFile
{
    public const int MaximumBytes=64<<20;
    public static byte[] Read(string path,CancellationToken token)
    {
        var plain=File.Exists(path); using var file=File.OpenRead(plain ? path : path+".br");
        if(file.Length is <=0 or >MaximumBytes) throw new InvalidDataException("The font file exceeds its size limit.");
        using var output=new MemoryStream(); using var brotli=plain ? null : new BrotliStream(file,CompressionMode.Decompress,true);
        Stream input=brotli is null ? file : brotli; var buffer=new byte[65536];
        while(true) { token.ThrowIfCancellationRequested(); var count=input.Read(buffer); if(count==0) break; if(output.Length+count>MaximumBytes) throw new InvalidDataException("The expanded font exceeds its size limit."); output.Write(buffer,0,count); }
        if(output.Length==0) throw new InvalidDataException("Empty font file."); return output.ToArray();
    }
}
