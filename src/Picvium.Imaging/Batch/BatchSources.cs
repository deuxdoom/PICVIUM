using Picvium.Core.Batch;

namespace Picvium.Imaging.Batch;

public static class BatchSources
{
    private static readonly HashSet<string> Extensions = ImageFormats.All.Where(f => f.IsAvailable).SelectMany(f => f.Extensions)
        .Select(e => "." + e).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public static IReadOnlyList<string> Enumerate(IEnumerable<string> paths, bool recursive, string? excludedFolder, CancellationToken token)
    {
        var output = string.IsNullOrWhiteSpace(excludedFolder) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludedFolder));
        var seen = new HashSet<string>(BatchPlan.PathComparer);
        var result = new List<string>();
        void Include(string file)
        {
            if (!Extensions.Contains(Path.GetExtension(file)) || !seen.Add(file)) return;
            if (result.Count >= BatchPlan.MaximumFiles) throw new ArgumentException("Too many source files.");
            result.Add(file);
        }
        var pending = new Stack<string>(paths.Select(Path.GetFullPath).Reverse());
        while (pending.TryPop(out var path))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                Include(path);
                continue;
            }
            if (output is not null && BatchPlan.PathComparer.Equals(Path.TrimEndingDirectorySeparator(path), output)) continue;
            var start = result.Count;
            var directories = new List<string>();
            // Check each entry before sorting. A single large folder must not block cancellation or the file limit.
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (entry is DirectoryInfo)
                {
                    if (recursive) directories.Add(entry.FullName);
                }
                else Include(entry.FullName);
            }
            result.Sort(start, result.Count - start, StringComparer.Ordinal);
            directories.Sort(StringComparer.Ordinal);
            for (var i = directories.Count - 1; i >= 0; i--) pending.Push(directories[i]);
        }
        token.ThrowIfCancellationRequested();
        return result.ToArray();
    }
    public static BatchPlan Plan(IEnumerable<string> sources, string output, string extension, BatchNaming naming, string? root, CancellationToken token)
    {
        var paths = sources.ToArray(); var names = new Dictionary<string, BatchNameData>(BatchPlan.PathComparer);
        var needsDate = naming.Template.Contains("{date", StringComparison.Ordinal);
        var needsMetadata = needsDate && naming.UseCaptureDate || naming.Template.Contains("{make}", StringComparison.Ordinal)
            || naming.Template.Contains("{model}", StringComparison.Ordinal);
        if (needsDate || needsMetadata)
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                DateTime? modified = null; ImageSourceInfo? source = null;
                try
                {
                    if (needsDate && !naming.UseCaptureDate)
                    {
                        var file = new FileInfo(path);
                        if (file.Exists) modified = file.LastWriteTime;
                    }
                    if (needsMetadata) source = ImageDecoder.ReadSourceInfo(path, token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageDecodeException or ImageMagick.MagickException or ArgumentException) { }
                names[path] = new(modified, source?.CapturedAt, source?.Metadata?.Make, source?.Metadata?.Model);
            }
        token.ThrowIfCancellationRequested();
        return BatchPlan.Create(paths, output, extension, naming: naming, nameData: names, sourceRoot: root);
    }
}
