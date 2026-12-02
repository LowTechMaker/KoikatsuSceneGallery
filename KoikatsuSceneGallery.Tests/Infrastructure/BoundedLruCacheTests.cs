using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class BoundedLruCacheTests
{
    [Fact]
    public void EvictsLeastRecentlyUsedEntryWhenCapacityExceeded()
    {
        var cache = new BoundedLruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("b", 2);
        cache.Set("c", 3);

        Assert.Equal(2, cache.Count);
        Assert.False(cache.TryPeek("a", out _));
        Assert.True(cache.TryPeek("b", out var b) && b == 2);
        Assert.True(cache.TryPeek("c", out var c) && c == 3);
    }

    [Fact]
    public void TryGetRefreshesRecencyWhileTryPeekDoesNot()
    {
        var cache = new BoundedLruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("b", 2);

        // TryPeek must not promote "a"
        Assert.True(cache.TryPeek("a", out var peeked) && peeked == 1);
        // TryGet promotes "a" above "b"
        Assert.True(cache.TryGet("a", out var got) && got == 1);

        cache.Set("c", 3);

        Assert.True(cache.TryPeek("a", out _));
        Assert.False(cache.TryPeek("b", out _));
        Assert.True(cache.TryPeek("c", out _));

        // Ensure TryPeek on "a" followed by another insert still lets "c" (MRU) beat "a"
        Assert.True(cache.TryPeek("a", out _));
        cache.Set("d", 4);
        Assert.False(cache.TryPeek("a", out _));
        Assert.True(cache.TryPeek("c", out _));
        Assert.True(cache.TryPeek("d", out _));
    }

    [Fact]
    public void GetOrAddInvokesFactoryOnceOnMissAndReusesCachedValue()
    {
        var cache = new BoundedLruCache<string, string>(4);
        var calls = 0;

        var first = cache.GetOrAdd("k", key =>
        {
            calls++;
            return key + "-value";
        });
        var second = cache.GetOrAdd("k", _ =>
        {
            calls++;
            return "other";
        });

        Assert.Equal("k-value", first);
        Assert.Same(first, second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void SetUpdatesExistingKeyInPlaceAndPromotesToMostRecent()
    {
        var cache = new BoundedLruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("b", 2);
        cache.Set("a", 10);
        cache.Set("c", 3);

        Assert.True(cache.TryPeek("a", out var a) && a == 10);
        Assert.False(cache.TryPeek("b", out _));
        Assert.True(cache.TryPeek("c", out var c) && c == 3);
    }

    [Fact]
    public void RemoveRemoveIfRemoveWhereAndClearWorkCorrectly()
    {
        var cache = new BoundedLruCache<string, int>(5);
        cache.Set("keep-1", 1);
        cache.Set("drop-1", 2);
        cache.Set("drop-2", 3);
        cache.Set("keep-2", 4);

        Assert.False(cache.RemoveIf("keep-1", value => value == 999));
        Assert.True(cache.TryPeek("keep-1", out _));

        Assert.True(cache.RemoveIf("keep-1", value => value == 1));
        Assert.False(cache.TryPeek("keep-1", out _));

        Assert.Equal(2, cache.RemoveWhere(key => key.StartsWith("drop-", StringComparison.Ordinal)));
        Assert.Equal(1, cache.Count);

        Assert.True(cache.Remove("keep-2"));
        Assert.False(cache.Remove("keep-2"));
        Assert.Equal(0, cache.Count);

        cache.Set("x", 42);
        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void RespectsCustomKeyComparer()
    {
        var cache = new BoundedLruCache<string, int>(2, StringComparer.OrdinalIgnoreCase);
        cache.Set("Path/One", 1);

        Assert.True(cache.TryGet("path/one", out var value));
        Assert.Equal(1, value);

        cache.Set("PATH/ONE", 2);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryPeek("path/one", out var updated) && updated == 2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ThrowsOnNonPositiveCapacity(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedLruCache<string, int>(capacity));
    }
}
