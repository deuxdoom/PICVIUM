using System.Security.Cryptography;
using Picvium.Core.Imaging;

namespace Picvium.Imaging;

internal static class AnnotationFonts
{
    private static readonly object Sync=new();
    private static readonly Dictionary<(string Path,long Length,long Modified),string> Paths=[];
    internal static string Resolve(string source,CancellationToken token)
    {
        if(File.Exists(source)) return source;
        var packed=new FileInfo(source+".br"); var key=(packed.FullName,packed.Length,packed.LastWriteTimeUtc.Ticks);
        lock(Sync)
        {
            token.ThrowIfCancellationRequested(); if(Paths.TryGetValue(key,out var cached) && File.Exists(cached)) return cached;
            var bytes=BundledFontFile.Read(source,token); var hash=Convert.ToHexString(SHA256.HashData(bytes));
            var directory=Path.Combine(ImagingEngine.TemporaryDirectory,"annotation-fonts");
            for(DirectoryInfo? current=new(directory);current is not null;current=current.Parent)
                if(current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("The annotation font cache cannot use links.");
            Directory.CreateDirectory(directory); var path=Path.Combine(directory,"font-"+hash+".otf");
            if(File.Exists(path))
            {
                if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("The annotation font cache cannot use links.");
                using var input=File.OpenRead(path); if(input.Length!=bytes.Length || Convert.ToHexString(SHA256.HashData(input))!=hash) throw new InvalidDataException("The annotation font cache is damaged.");
            }
            else
            {
                var temporary=Path.Combine(directory,"font-"+Guid.NewGuid().ToString("N")+".tmp");
                try
                {
                    using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { output.Write(bytes); output.Flush(true); }
                    token.ThrowIfCancellationRequested();
                    try { File.Move(temporary,path,false); } catch(IOException) when(File.Exists(path)) { using var input=File.OpenRead(path); if(Convert.ToHexString(SHA256.HashData(input))!=hash) throw; }
                }
                finally { if(File.Exists(temporary)) File.Delete(temporary); }
            }
            Paths[key]=path; return path;
        }
    }
}
