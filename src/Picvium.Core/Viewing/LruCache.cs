namespace Picvium.Core.Viewing;

/// <summary>
/// A size-budgeted least-recently-used cache (thumbnails, T2-02). Owns its values: an evicted or replaced value is
/// passed to <c>evicted</c> (e.g. to detach and dispose a bitmap). Not thread-safe; use it from one UI context.
/// </summary>
public sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private readonly LinkedList<(TKey Key, TValue Value, long Size)> _order = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value, long Size)>> _entries;
    private readonly Action<TKey, TValue>? _evicted;

    public LruCache(long budget, Action<TKey, TValue>? evicted = null, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        Budget = budget;
        _evicted = evicted;
        _entries = new(comparer);
    }

    public long Budget { get; }
    public long Size { get; private set; }
    public int Count => _entries.Count;
    public IReadOnlyList<TKey> Keys => _entries.Keys.ToArray();

    public bool TryGet(TKey key, out TValue value)
    {
        if (_entries.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Adds or replaces a value, then evicts the least recently used ones while over budget (never the new one).</summary>
    public void Add(TKey key, TValue value, long size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        if (_entries.Remove(key, out var old))
        {
            _order.Remove(old);
            Size -= old.Value.Size;
            if (!ReferenceEquals(old.Value.Value, value)) _evicted?.Invoke(key, old.Value.Value);
        }
        _entries[key] = _order.AddFirst((key, value, size));
        Size += size;
        while (Size > Budget && _order.Last is { } last && last != _order.First)
        {
            _order.RemoveLast();
            _entries.Remove(last.Value.Key);
            Size -= last.Value.Size;
            _evicted?.Invoke(last.Value.Key, last.Value.Value);
        }
    }

    /// <summary>Drops one entry (e.g. a file that changed), passing its value to the eviction callback.</summary>
    public bool Remove(TKey key)
    {
        if (!_entries.Remove(key, out var node)) return false;
        _order.Remove(node);
        Size -= node.Value.Size;
        _evicted?.Invoke(key, node.Value.Value);
        return true;
    }

    /// <summary>Removes everything, passing each value to the eviction callback.</summary>
    public void Clear()
    {
        foreach (var (key, value, _) in _order.ToArray()) _evicted?.Invoke(key, value);
        _order.Clear();
        _entries.Clear();
        Size = 0;
    }
}
