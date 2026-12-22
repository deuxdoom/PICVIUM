namespace Picvium.Core.Viewing;

/// <summary>A snapshot order. Each random cycle visits every file once.</summary>
public sealed class SlideshowSequence
{
    private readonly string[] _paths;
    private readonly bool _random, _repeat;
    private readonly Random _rng;
    private int _index;
    public SlideshowSequence(IEnumerable<string> paths, string current, bool random, bool repeat, Random? rng = null)
    {
        _paths = paths.ToArray(); _random = random; _repeat = repeat; _rng = rng ?? Random.Shared;
        var index = Array.IndexOf(_paths, current);
        if (_random)
        {
            Shuffle(); index = Array.IndexOf(_paths, current);
            if (index >= 0) (_paths[0], _paths[index]) = (_paths[index], _paths[0]);
            _index = 0;
        }
        else _index = Math.Max(0, index);
    }
    /// <summary>Follow a manually selected image in the existing order without reshuffling.</summary>
    public bool Select(string current)
    {
        if (_index < _paths.Length && _paths[_index] == current) return true;
        var index = Array.IndexOf(_paths, current);
        if (index < 0) return false;
        _index = index;
        return true;
    }

    /// <summary>Skips removed files and stale entries even when repeat is enabled.</summary>
    public string? NextAvailable(ImageFolder folder)
    {
        // A random wrap can put the last survivors before the previous cursor.
        // Search the remainder of this cycle and at most one full new cycle.
        var remaining = _paths.Length - _index - 1;
        for (var i = 0; i < remaining + _paths.Length; i++)
        {
            var path = Next();
            if (path is null) break;
            if (folder.IndexOf(path) >= 0 && !folder.PathComparer.Equals(path, folder.Current)) return path;
        }
        return null;
    }

    public string? Next()
    {
        if (_paths.Length == 0) return null;
        if (++_index < _paths.Length) return _paths[_index];
        if (!_repeat) return null;
        var previous = _paths[^1];
        if (_random)
        {
            Shuffle();
            if (_paths.Length > 1 && _paths[0] == previous) (_paths[0], _paths[1]) = (_paths[1], _paths[0]);
        }
        _index = 0; return _paths[0];
    }
    private void Shuffle()
    {
        for (var i = _paths.Length - 1; i > 0; i--)
        { var j = _rng.Next(i + 1); (_paths[i], _paths[j]) = (_paths[j], _paths[i]); }
    }
}
