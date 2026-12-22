using System.Collections;
using Picvium.Core.Viewing;

namespace Picvium.App;

/// <summary>Indexed source for the virtualized filmstrip: file names and bindings exist only for visited items.</summary>
internal sealed class ThumbnailItems(ImageFolder folder) : IList
{
    // A missing file can be removed from ImageFolder immediately before the list is reset.
    private readonly string[] _paths = folder.Paths.ToArray();
    private readonly StringComparer _comparer = folder.PathComparer;
    private readonly Dictionary<string, ThumbnailItem> _created = new(folder.PathComparer);
    internal int CreatedCount => _created.Count;
    internal ThumbnailItem? FindCreated(string path) => _created.GetValueOrDefault(path);

    public int Count { get; } = folder.Count;
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public object this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            var path = _paths[index];
            if (!_created.TryGetValue(path, out var item)) _created.Add(path, item = new ThumbnailItem(path, index));
            return item;
        }
        set => throw new NotSupportedException();
    }

    public int IndexOf(object? value) => value is ThumbnailItem item && item.Index >= 0 && item.Index < Count
        && _comparer.Equals(_paths[item.Index], item.Path) ? item.Index : -1;
    public bool Contains(object? value) => IndexOf(value) >= 0;
    public IEnumerator GetEnumerator() { for (var i = 0; i < Count; i++) yield return this[i]; }
    public void CopyTo(Array array, int index) { for (var i = 0; i < Count; i++) array.SetValue(this[i], index + i); }
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
