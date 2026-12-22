using System.Text;
using System.Text.Json;
using ImageMagick;

// T1-FMT-A engine probe. Usage: <report.json> [fixture directory]
// 1) dumps every format the engine reports, 2) round-trips the target formats the engine can write,
// 3) reads every file in the fixture directory with auto-detection. Engine round-trips are not
// independent evidence: they only show that the engine's own writer and reader agree.
if (args.Length is < 1 or > 2)
    throw new ArgumentException("Usage: <report.json> [fixture directory]");

// Refuse an existing report/image before any engine work, like the precision probe.
using var output = new StreamWriter(new FileStream(args[0], FileMode.CreateNew, FileAccess.Write));

var formats = MagickNET.SupportedFormats.Select(f => new
{
    Format = f.Format.ToString(),
    Module = f.ModuleFormat.ToString(),
    f.Description,
    f.MimeType,
    Read = f.SupportsReading,
    Write = f.SupportsWriting,
    MultiFrame = f.SupportsMultipleFrames,
    f.Version,
}).OrderBy(f => f.Format).ToArray();

(string Name, MagickFormat Format, int Frames)[] targets =
[
    ("BMP", MagickFormat.Bmp, 1), ("DIB", MagickFormat.Dib, 1), ("GIF", MagickFormat.Gif, 3),
    ("PNG", MagickFormat.Png, 1), ("APNG", MagickFormat.APng, 3), ("JPEG", MagickFormat.Jpeg, 1),
    ("TIFF", MagickFormat.Tiff, 3), ("WEBP", MagickFormat.WebP, 3), ("AVIF", MagickFormat.Avif, 1),
    ("HEIC", MagickFormat.Heic, 1), ("JXL", MagickFormat.Jxl, 1), ("JP2", MagickFormat.Jp2, 1),
    ("J2K", MagickFormat.J2k, 1), ("JPC", MagickFormat.Jpc, 1), ("PCX", MagickFormat.Pcx, 1),
    ("DCX", MagickFormat.Dcx, 3), ("TGA", MagickFormat.Tga, 1), ("PSD", MagickFormat.Psd, 1),
    ("ICO", MagickFormat.Ico, 3), ("CUR", MagickFormat.Cur, 1), ("WBMP", MagickFormat.Wbmp, 1),
    ("PICT", MagickFormat.Pict, 1), ("SVG", MagickFormat.Svg, 1), ("WMF", MagickFormat.Wmf, 1),
    ("EMF", MagickFormat.Emf, 1), ("EPS", MagickFormat.Eps, 1), ("PDF", MagickFormat.Pdf, 1),
    ("EXR", MagickFormat.Exr, 1), ("DNG", MagickFormat.Dng, 1),
];

var roundTrips = targets.Select(t => RoundTrip(t.Name, t.Format, t.Frames)).ToArray();
var fixtures = args.Length == 2 && Directory.Exists(args[1])
    ? Directory.EnumerateFiles(args[1]).Order().Select(ReadFixture).ToArray()
    : [];

var report = new
{
    Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
    Engine = MagickNET.Version,
    ImageMagick = MagickNET.ImageMagickVersion,
    MagickNET.Delegates,
    FormatCount = formats.Length,
    Formats = formats,
    RoundTrips = roundTrips,
    Fixtures = fixtures,
};
output.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
foreach (var r in roundTrips)
    Console.WriteLine(r);
foreach (var f in fixtures)
    Console.WriteLine(f);
return;

static object RoundTrip(string name, MagickFormat format, int frames)
{
    var info = MagickNET.SupportedFormats.FirstOrDefault(f => f.Format == format);
    if (info is null)
        return new { Name = name, Result = "NOT-REGISTERED" };
    if (!info.SupportsWriting)
        return new { Name = name, Result = info.SupportsReading ? "READ-ONLY (needs external fixture)" : "NO-READ-NO-WRITE" };
    try
    {
        using var source = new MagickImageCollection();
        for (var i = 0; i < frames; i++)
            source.Add(Pattern(format == MagickFormat.Ico ? (uint)(16 * (i + 1)) : 64, format == MagickFormat.Ico ? (uint)(16 * (i + 1)) : 48, i));
        var bytes = source.ToByteArray(format);
        using var explicitRead = new MagickImageCollection(bytes, new MagickReadSettings { Format = format });
        string detected;
        try
        {
            using var auto = new MagickImageCollection(bytes);
            detected = auto[0].Format.ToString();
        }
        catch (MagickException ex)
        {
            detected = "auto-detect failed: " + ex.GetType().Name;
        }
        var first = explicitRead[0];
        double? meanError = null;
        if (first.Width == source[0].Width && first.Height == source[0].Height)
        {
            using var a = source[0].GetPixels();
            using var b = first.GetPixels();
            var x = a.ToByteArray(PixelMapping.RGB)!;
            var y = b.ToByteArray(PixelMapping.RGB)!;
            meanError = Math.Round(x.Zip(y, (p, q) => Math.Abs(p - q)).Average(), 3);
        }
        return new
        {
            Name = name, Result = "ROUND-TRIP", Bytes = bytes.Length, FramesWritten = frames, FramesRead = explicitRead.Count,
            Size = $"{first.Width}x{first.Height}", Detected = detected, MeanAbsErrorRgb = meanError,
        };
    }
    catch (Exception ex)
    {
        return new { Name = name, Result = "FAIL", Error = ex.GetType().Name, Message = Trim(ex.Message) };
    }
}

static object ReadFixture(string path)
{
    var header = new byte[16];
    using (var stream = File.OpenRead(path))
        _ = stream.Read(header);
    try
    {
        using var images = new MagickImageCollection(path);
        return new
        {
            File = Path.GetFileName(path), Result = "READ", Frames = images.Count, Format = images[0].Format.ToString(),
            Size = $"{images[0].Width}x{images[0].Height}", Header = Convert.ToHexString(header),
        };
    }
    catch (Exception ex)
    {
        return new { File = Path.GetFileName(path), Result = "FAIL", Error = ex.GetType().Name, Message = Trim(ex.Message), Header = Convert.ToHexString(header) };
    }
}

static MagickImage Pattern(uint width, uint height, int seed)
{
    var data = new byte[width * height * 4];
    for (var y = 0; y < height; y++)
    for (var x = 0; x < width; x++)
    {
        var i = (int)((y * width + x) * 4);
        data[i] = (byte)(x * 255 / Math.Max(1, width - 1));
        data[i + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
        data[i + 2] = (byte)((seed * 80 + x + y) % 256);
        data[i + 3] = 255;
    }
    return new MagickImage(data, new PixelReadSettings(width, height, StorageType.Char, PixelMapping.RGBA));
}

static string Trim(string message)
{
    var single = message.ReplaceLineEndings(" ");
    return single.Length <= 220 ? single : single[..220] + "…";
}
