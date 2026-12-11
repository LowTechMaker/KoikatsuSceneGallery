using KoikatsuSceneGallery.Helpers;
using Xunit;

namespace KoikatsuSceneGallery.Tests.Infrastructure;

public sealed class KeyedLazyPoolTests
{
    [Fact]
    public void GetOrCreateInvokesFactoryOncePerKeyAndDefersUnrequestedKeys()
    {
        var pool = new KeyedLazyPool<string, object>(StringComparer.Ordinal);
        var createdCount = 0;

        var first = pool.GetOrCreate("scenes", _ =>
        {
            createdCount++;
            return new object();
        });
        var second = pool.GetOrCreate("scenes", _ =>
        {
            createdCount++;
            return new object();
        });

        Assert.Same(first, second);
        Assert.Equal(1, createdCount);
        Assert.Equal(1, pool.Count);
        Assert.True(pool.Contains("scenes"));
        Assert.False(pool.Contains("characters"));
    }

    [Fact]
    public void TryGetAndCreatedEntriesDoNotTriggerInstantiation()
    {
        var pool = new KeyedLazyPool<int, string>();

        Assert.False(pool.TryGet(1, out var missing));
        Assert.Null(missing);
        Assert.Empty(pool.CreatedEntries);
        Assert.Empty(pool.CreatedValues);

        _ = pool.GetOrCreate(2, key => $"tab-{key}");

        Assert.True(pool.TryGet(2, out var existing));
        Assert.Equal("tab-2", existing);
        Assert.Single(pool.CreatedEntries);
        Assert.Single(pool.CreatedValues);
    }

    [Fact]
    public void ClearRemovesAllInstantiatedEntries()
    {
        var pool = new KeyedLazyPool<int, int>();
        Assert.Equal(10, pool.GetOrCreate(1, static k => k * 10));
        Assert.Equal(20, pool.GetOrCreate(2, static k => k * 10));

        pool.Clear();

        Assert.Equal(0, pool.Count);
        Assert.False(pool.Contains(1));
        Assert.False(pool.Contains(2));
    }
}
