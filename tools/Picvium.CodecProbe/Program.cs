using System.Diagnostics;
using System.Text.Json;
using ImageMagick;

if (args.Length is < 2 or > 3)
    throw new ArgumentException("Usage: <independent 16-bit PNG fixture> <new report path> [native directory]");

if (args.Length == 3)
    MagickNET.SetNativeLibraryDirectory(args[2]);

using var precision = new MagickImage(args[0]);
using var pixels = precision.GetPixels();
var values = pixels.ToShortArray(PixelMapping.RGB)!.Where((_, i) => i % 3 == 0).ToArray();
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();
using var process = Process.GetCurrentProcess();
process.Refresh();
var before = process.PrivateMemorySize64;
using var large = new MagickImage(MagickColors.Green, 4096, 4096);
large.HasAlpha = true;
using var largePixels = large.GetPixels();
_ = largePixels.GetPixel(0, 0).ToArray();
process.Refresh();
var after = process.PrivateMemorySize64;
var result = new
{
    MagickNET.Version,
    QuantumDepth = Quantum.Depth,
    Samples = values,
    Width = large.Width,
    Height = large.Height,
    Channels = large.ChannelCount,
    PrivateBytesBefore = before,
    PrivateBytesAfter = after,
    PrivateBytesDelta = after - before,
    LoadedNativeModules = process.Modules.Cast<ProcessModule>()
        .Where(m => m.ModuleName.StartsWith("Magick.Native", StringComparison.Ordinal))
        .Select(m => m.FileName).ToArray(),
};
var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
// A probe must never overwrite an existing report or image.
using var report = new StreamWriter(new FileStream(args[1], FileMode.CreateNew, FileAccess.Write));
report.WriteLine(json);
Console.WriteLine(json);
