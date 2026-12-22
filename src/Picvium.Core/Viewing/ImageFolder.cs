namespace Picvium.Core.Viewing;

/// <summary>Where a navigation command goes.</summary>
public enum NavigationStep
{
    First,
    Previous,
    Next,
    Last,
}

/// <summary>
/// The openable images of one folder in display order (natural file-name order) and the current one (T1-02).
/// Paths are compared with <see cref="PathComparer"/>: case-insensitive where the file system usually is.
/// </summary>
public sealed class ImageFolder
{
    private readonly List<string> _paths;
    private readonly Dictionary<string, int> _indices;

    /// <param name="paths">Files to step through; <paramref name="current"/> is added if it is missing (for example
    /// a file opened through "all files" whose extension is not in the list).</param>
    public ImageFolder(string folder, IEnumerable<string> paths, string current, StringComparer pathComparer,
        Comparison<string>? order = null, bool wrap = false)
    {
        Folder = folder;
        PathComparer = pathComparer;
        _paths = paths.Distinct(pathComparer).ToList();
        if (!_paths.Contains(current, pathComparer))
            _paths.Add(current);
        _paths.Sort(order ?? ((a, b) => NaturalFileNameComparer.Compare(Path.GetFileName(a.AsSpan()), Path.GetFileName(b.AsSpan()))));
        Wrap = wrap;
        _indices = new Dictionary<string, int>(_paths.Count, pathComparer);
        for (var i = 0; i < _paths.Count; i++) _indices.Add(_paths[i], i);
        Index = _indices[current];
    }

    public string Folder { get; }
    public bool Wrap { get; }

    public StringComparer PathComparer { get; }

    public int Count => _paths.Count;

    /// <summary>Zero-based position of <see cref="Current"/>.</summary>
    public int Index { get; private set; }

    public string Current => _paths[Index];

    public IReadOnlyList<string> Paths => _paths;

    /// <summary>The path a step leads to, or null at the start/end (no wrap-around).</summary>
    public string? Target(NavigationStep step)
    {
        var index = step switch
        {
            NavigationStep.First => 0,
            NavigationStep.Previous => Index - 1,
            NavigationStep.Next => Index + 1,
            _ => Count - 1,
        };
        if (Wrap && Count > 1) index = (index + Count) % Count;
        return index >= 0 && index < Count && index != Index ? _paths[index] : null;
    }

    /// <summary>Zero-based position of <paramref name="path"/>, or -1.</summary>
    public int IndexOf(string path) => _indices.GetValueOrDefault(path, -1);

    /// <summary>Makes <paramref name="path"/> current; false if it is not in this folder list.</summary>
    public bool Select(string path)
    {
        var index = IndexOf(path);
        if (index < 0)
            return false;
        Index = index;
        return true;
    }

    /// <summary>Drops a file that disappeared; the current position stays on the same file where possible.</summary>
    public bool Remove(string path)
    {
        var index = IndexOf(path);
        if (index < 0 || _paths.Count == 1)
            return false;
        _paths.RemoveAt(index);
        _indices.Remove(path);
        for (var i = index; i < _paths.Count; i++) _indices[_paths[i]] = i;
        if (index < Index || Index >= _paths.Count)
            Index--;
        return true;
    }
}
