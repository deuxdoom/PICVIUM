using Picvium.Core.Settings;
using Picvium.Core.Viewing;
using Picvium.Imaging;

namespace Picvium.App;

public partial class MainWindow
{
    private static ImageFolder OrderedFolder(string directory, IEnumerable<string> source, string? current, ViewerSettings settings, CancellationToken token)
    {
        var paths = source.ToList();
        if (settings.HideRawJpeg)
        {
            var raw = paths.Where(IsRawPath)
                .Select(p => Path.Combine(Path.GetDirectoryName(p)!, Path.GetFileNameWithoutExtension(p))).ToHashSet(PathComparer);
            paths.RemoveAll(p => !PathComparer.Equals(p, current) && Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".jpeg"
                && raw.Contains(Path.Combine(Path.GetDirectoryName(p)!, Path.GetFileNameWithoutExtension(p))));
        }
        var values = new Dictionary<string, (long Size, DateTime Modified, DateTime? Captured)>(PathComparer);
        if (settings.Sort is >= 2 and <= 4)
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path);
                    DateTime? captured = null;
                    if (settings.Sort == 3)
                        try { captured = ImageDecoder.ReadCapturedDate(path, token); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageMagick.MagickException or ImageDecodeException or ArgumentException) { }
                    values[path] = (info.Length, info.LastWriteTimeUtc, captured);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { values[path] = default; }
            }
        int Compare(string a, string b)
        {
            var left = values.GetValueOrDefault(a); var right = values.GetValueOrDefault(b);
            // Missing capture dates stay at the end for both directions.
            if (settings.Sort == 3 && left.Captured.HasValue != right.Captured.HasValue) return left.Captured.HasValue ? -1 : 1;
            var result = settings.Sort switch
            {
                1 => StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b)),
                2 => left.Modified.CompareTo(right.Modified),
                3 => Nullable.Compare(left.Captured, right.Captured),
                4 => left.Size.CompareTo(right.Size),
                5 => StringComparer.OrdinalIgnoreCase.Compare(Path.GetExtension(a), Path.GetExtension(b)),
                _ => 0,
            };
            if (result == 0) result = NaturalFileNameComparer.Compare(Path.GetFileName(a.AsSpan()), Path.GetFileName(b.AsSpan()));
            if (result == 0) result = StringComparer.Ordinal.Compare(a, b);
            return settings.Descending ? -Math.Sign(result) : result;
        }
        token.ThrowIfCancellationRequested();
        // Opening a folder has no explicit current image. Choose the first item only
        // after applying the RAW+JPEG filter and the user's sort order.
        var result = new ImageFolder(directory, paths, current ?? paths[0], PathComparer, Compare, settings.Wrap);
        token.ThrowIfCancellationRequested();
        if (current is null) result.Select(result.Paths[0]);
        return result;
    }
}
