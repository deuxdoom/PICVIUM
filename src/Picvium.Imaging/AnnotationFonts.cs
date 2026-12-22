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
            bool Intact() { using var input=File.OpenRead(path); return input.Length==bytes.Length && Convert.ToHexString(SHA256.HashData(input))==hash; }
            if(File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("The annotation font cache cannot use links.");
            if(!File.Exists(path) || !Intact())
            {
                // A cut or changed cache file would otherwise make every later annotation fail; the bundled font replaces it.
                File.Delete(path);
                var temporary=Path.Combine(directory,"font-"+Guid.NewGuid().ToString("N")+".tmp");
                try
                {
                    using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { output.Write(bytes); output.Flush(true); }
                    token.ThrowIfCancellationRequested();
                    try { File.Move(temporary,path,false); } catch(IOException) when(File.Exists(path)) { if(!Intact()) throw; }
                }
                finally { if(File.Exists(temporary)) File.Delete(temporary); }
            }
            Paths[key]=path; return path;
        }
    }
}
