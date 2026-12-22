using Picvium.Core.Viewing;

namespace Picvium.Core.Tests;

public sealed class LruCacheTests
{
    [Fact]
    public void LeastRecentlyUsedValuesLeaveFirstAndAreHandedBack()
    {
        var evicted = new List<string>();
        var cache = new LruCache<string, string>(100, (key, value) => evicted.Add(key + "=" + value), StringComparer.OrdinalIgnoreCase);
        cache.Add("a", "1", 40);
        cache.Add("b", "2", 40);
        Assert.True(cache.TryGet("A", out var a)); // case-insensitive paths; "a" becomes the most recent
        Assert.Equal("1", a);
        cache.Add("c", "3", 40);
        Assert.Equal(["b=2"], evicted);
        Assert.Equal((2, 80L), (cache.Count, cache.Size));
        cache.Add("a", "1b", 30); // replacing hands the old value back
        Assert.Equal(["b=2", "a=1"], evicted);
        Assert.True(cache.Remove("c"));
        Assert.False(cache.Remove("c"));
        cache.Clear();
        Assert.Equal(["b=2", "a=1", "c=3", "a=1b"], evicted);
        Assert.Equal((0, 0L), (cache.Count, cache.Size));
    }

    [Fact]
    public void AnOversizedValueStaysUntilTheNextAddAndBudgetMustBePositive()
    {
        var evicted = 0;
        var cache = new LruCache<int, int>(10, (_, _) => evicted++);
        cache.Add(1, 1, 50);
        Assert.Equal(1, cache.Count);
        cache.Add(2, 2, 5);
        Assert.Equal((1, 1), (cache.Count, evicted));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LruCache<int, int>(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.Add(3, 3, -1));
    }
}
