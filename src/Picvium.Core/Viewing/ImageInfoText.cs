using System.Globalization;
using Picvium.Core.Imaging;

namespace Picvium.Core.Viewing;

/// <summary>Culture-independent numeric labels; the UI provides translated field names and date sources.</summary>
public static class ImageInfoText
{
    public static string Dimensions(ImagePixelSize size)
        => FormattableString.Invariant($"{size.Width} × {size.Height} ({size.PixelCount / 1_000_000.0:0.00} MP)");

    /// <summary>KB/MB/GB as Windows Explorer and the reference viewers show them (1 KB = 1024 bytes, user instruction
    /// T-UI-06); the exact count is <see cref="ExactBytes"/>.</summary>
    public static string FileSize(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        return bytes switch
        {
            >= 1L << 30 => FormattableString.Invariant($"{bytes / (double)(1L << 30):0.00} GB"),
            >= 1L << 20 => FormattableString.Invariant($"{bytes / (double)(1L << 20):0.00} MB"),
            _ => FormattableString.Invariant($"{bytes / 1024.0:0.#} KB"),
        };
    }

    public static string ExactBytes(long bytes) => bytes.ToString("#,0", CultureInfo.InvariantCulture);

    public static string Zoom(double zoom) => FormattableString.Invariant($"{zoom * 100:0.#}%");

    public static string Date(DateTime date) => date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public static string Date(DateTimeOffset date, bool includeOffset = false)
        => date.ToString(includeOffset ? "yyyy-MM-dd HH:mm:ss zzz" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
