using System.Globalization;
using ImageMagick;

namespace Picvium.Imaging;

/// <summary>Bounded, managed source metadata; no engine/profile objects survive decoding.</summary>
public sealed partial record ImageMetadata
{
    public string? Make { get; init; }
    public string? Model { get; init; }
    public string? Lens { get; init; }
    public string? Software { get; init; }
    public string? Exposure { get; init; }
    public double? Aperture { get; init; }
    public uint? Iso { get; init; }
    public double? FocalLength { get; init; }
    public double? ExposureBias { get; init; }
    public ushort? Flash { get; init; }
    public ushort? ExposureProgram { get; init; }
    public ushort? MeteringMode { get; init; }
    public ushort? WhiteBalance { get; init; }
    public ushort? ExifColorSpace { get; init; }
    public int? Orientation { get; init; }
    public DateTime? DigitizedAt { get; init; }
    public TimeSpan? DigitizedOffset { get; init; }
    public string? NativeColorSpace { get; init; }
    public string? IccDescription { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public double? Altitude { get; init; }
    public int SourceWidth { get; init; }
    public int SourceHeight { get; init; }

    internal static ImageMetadata Read(MagickImage image)
    {
        // Access each optional tag independently: one damaged tag cannot hide the other sections or pixels.
        var profile = Optional(() => image.GetExifProfile());
        string? Text(ExifTag<string> tag) => Clean(Optional(() => profile?.GetValue(tag)?.Value));
        double? Number(ExifTag<Rational> tag) => Finite(Optional(() => profile?.GetValue(tag)?.Value.ToDouble()), positive: true);
        ushort? Short(ExifTag<ushort> tag) => Optional(() => profile?.GetValue(tag)?.Value);
        var exposure = Optional(() => profile?.GetValue(ExifTag.ExposureTime)?.Value);
        var iso = Optional(() => profile?.GetValue(ExifTag.ISOSpeedRatings)?.Value);
        var digitized = ReadDate(Text(ExifTag.DateTimeDigitized), Text(ExifTag.OffsetTimeDigitized));
        var latitude = Coordinate(Optional(() => profile?.GetValue(ExifTag.GPSLatitude)?.Value), Text(ExifTag.GPSLatitudeRef), 'N', 'S', 90);
        var longitude = Coordinate(Optional(() => profile?.GetValue(ExifTag.GPSLongitude)?.Value), Text(ExifTag.GPSLongitudeRef), 'E', 'W', 180);
        var altitude = Finite(Optional(() => profile?.GetValue(ExifTag.GPSAltitude)?.Value.ToDouble()));
        var altitudeRef = Optional(() => profile?.GetValue(ExifTag.GPSAltitudeRef)?.Value);
        return new()
        {
            Make = Text(ExifTag.Make), Model = Text(ExifTag.Model), Lens = Text(ExifTag.LensModel), Software = Text(ExifTag.Software),
            Exposure = exposure is { Denominator: > 0, Numerator: > 0 } e
                ? e.Numerator == 1 ? $"1/{e.Denominator} s" : e.ToDouble().ToString("0.######", CultureInfo.InvariantCulture) + " s" : null,
            Aperture = Number(ExifTag.FNumber), Iso = iso is { Length: > 0 } && iso[0] > 0 ? iso[0] : null,
            FocalLength = Number(ExifTag.FocalLength), ExposureBias = Finite(Optional(() => profile?.GetValue(ExifTag.ExposureBiasValue)?.Value.ToDouble())),
            Flash = Short(ExifTag.Flash), ExposureProgram = Short(ExifTag.ExposureProgram), MeteringMode = Short(ExifTag.MeteringMode),
            WhiteBalance = Short(ExifTag.WhiteBalance), ExifColorSpace = Short(ExifTag.ColorSpace),
            Orientation = (int)image.Orientation is >= 1 and <= 8 ? (int)image.Orientation : null,
            DigitizedAt = digitized.Date, DigitizedOffset = digitized.Offset, NativeColorSpace = image.ColorSpace.ToString(),
            // Native ImageMagick understands ICC v4 mluc; the managed profile reader in v15 only reads desc/text.
            IccDescription = image.ProfileNames.Contains("icc") ? Clean(Optional(() => image.GetAttribute("icc:description")))
                ?? Clean(Optional(() => image.GetColorProfile()?.Description)) ?? "ICC (description unavailable)" : null,
            Latitude = latitude, Longitude = longitude, Altitude = altitudeRef is 0 or 1 && altitude is >= 0 ? altitudeRef == 1 ? -altitude : altitude : null,
            SourceWidth = (int)image.Width, SourceHeight = (int)image.Height,
            Descriptive = ReadDescriptive(image),
        };
    }

    private static T Optional<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is MagickException or ArgumentException or InvalidOperationException or OverflowException or FormatException or NotSupportedException)
        { return default!; }
    }

    // Do not format arbitrary profiles/arrays. Limit known strings before trimming or UI allocation.
    internal static string? Clean(string? text)
    {
        if (text is null) return null;
        var limited = text[..Math.Min(text.Length, 512)];
        var clean = new string(limited.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? null : clean + (text.Length > 512 ? "…" : "");
    }

    private static double? Finite(double? value, bool positive = false)
        => value is { } n && double.IsFinite(n) && (!positive || n > 0) ? n : null;

    private static double? Coordinate(Rational[]? parts, string? reference, char positive, char negative, int maximum)
    {
        if (parts is not { Length: 3 } || reference?.Length != 1 || (reference[0] != positive && reference[0] != negative)) return null;
        if (parts.Any(p => p.Denominator == 0)) return null;
        var d = parts[0].ToDouble(); var m = parts[1].ToDouble(); var s = parts[2].ToDouble();
        if (!double.IsFinite(d + m + s) || d > maximum || m >= 60 || s >= 60) return null;
        var value = d + m / 60 + s / 3600;
        return value <= maximum ? reference[0] == negative ? -value : value : null;
    }

    internal static (DateTime? Date, TimeSpan? Offset) ReadDate(string? text, string? offset)
    {
        if (text is null || text.Length > 32 || offset?.Length > 8) return default;
        if (!DateTime.TryParseExact(text?.Trim(), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return default;
        TimeSpan? zone = null;
        if (offset is { Length: 6 } && offset[0] is '+' or '-' && offset[3] == ':'
            && DateTimeOffset.TryParseExact($"{text!.Trim()} {offset}", "yyyy:MM:dd HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var zoned)) zone = zoned.Offset;
        return (DateTime.SpecifyKind(date, DateTimeKind.Unspecified), zone);
    }
}
