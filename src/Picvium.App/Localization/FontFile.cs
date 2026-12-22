namespace Picvium.App.Localization;

/// <summary>Shared bounded OTF/Brotli reader used by both UI fonts and native annotations.</summary>
internal static class FontFile
{
    internal const int MaxBytes=Picvium.Core.Imaging.BundledFontFile.MaximumBytes;
    internal static byte[] Read(string path,CancellationToken token)=>Picvium.Core.Imaging.BundledFontFile.Read(path,token);
}
