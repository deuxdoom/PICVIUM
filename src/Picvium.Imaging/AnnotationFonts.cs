using System.Security.Cryptography;
using Picvium.Core.Editing;
using Picvium.Core.Imaging;
using Picvium.Imaging.Platform;

namespace Picvium.Imaging;

/// <summary>
/// Fonts for text drawn into the image. The engine draws one string with one font file and leaves missing characters
/// blank, so the first font that has every character is used: the bundled SUIT for Korean and Latin, then the
/// operating system's sans-serif of the chosen language, then those of the other languages.
/// </summary>
internal static class AnnotationFonts
{
    private const string Bundled="SUIT-Regular.otf";
    private static bool UsesBundled(AnnotationFont font)=>font is AnnotationFont.Latin or AnnotationFont.Korean;
    /// <summary>The family that draws ordinary text of this language on this computer; null when none is installed.</summary>
    internal static string? FamilyName(AnnotationFont font)
        =>UsesBundled(font) ? "SUIT" : SystemFontFiles.For(font).Select(f=>f.Name).FirstOrDefault();
    internal static string Choose(AnnotationFont font,string text,CancellationToken token)
    {
        if(!Enum.IsDefined(font)) throw new ArgumentOutOfRangeException(nameof(font));
        string BundledPath()=>Resolve(Path.Combine(AppContext.BaseDirectory,"fonts",Bundled),token);
        var system=Enum.GetValues<AnnotationFont>().OrderBy(f=>f!=font).SelectMany(SystemFontFiles.For).Select(f=>f.Path).Distinct();
        var candidates=UsesBundled(font) ? system.Prepend(BundledPath()) : system.Append(BundledPath());
        string? best=null; var fewest=int.MaxValue;
        foreach(var path in candidates)
        {
            token.ThrowIfCancellationRequested();
            var missing=FontCoverage.Missing(path,text); if(missing==0) return path;
            if(missing<fewest) { best=path; fewest=missing; }
        }
        return best!; // The bundled font is always a candidate.
    }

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
