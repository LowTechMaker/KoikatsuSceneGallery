using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// A read that started earlier must never replace what a later read stored, and
/// nothing read before an invalidation may be stored after it.
/// </summary>
public sealed class PostSidecarCacheOrderingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static PostMetadataDocument Sidecar(string artworkId, string title) => new(
        PostMetadataDocument.CurrentSchemaVersion,
        "pixiv",
        artworkId,
        "Author",
        "author-1",
        title,
        null,
        1,
        [],
        DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task EarlierGetOrReadFinishingLastDoesNotReplaceANewerRefresh()
    {
        var cache = new PostSidecarCache();
        const string author = @"C:\Library\Author (a1)";
        using var slowReadStarted = new ManualResetEventSlim();
        using var releaseSlowRead = new ManualResetEventSlim();

        IReadOnlyList<PostMetadataDocument> SlowOld(string _, CancellationToken __)
        {
            slowReadStarted.Set();
            releaseSlowRead.Wait(Timeout);
            return [Sidecar("1", "old")];
        }

        var earlier = cache.GetOrReadAsync([author], SlowOld, (_, _) => { }, CancellationToken.None, 1);
        Assert.True(slowReadStarted.Wait(Timeout));

        var refreshed = await cache.RefreshDirectoriesAsync(
            [author], (_, _) => [Sidecar("1", "new")], (_, _) => { }, CancellationToken.None, 1)
            .WaitAsync(Timeout);
        Assert.Equal("new", Assert.Single(refreshed).Title);

        releaseSlowRead.Set();
        Assert.Equal("old", Assert.Single(await earlier.WaitAsync(Timeout)).Title);

        var reads = 0;
        var cached = await cache.GetOrReadAsync(
            [author], (_, _) => { reads++; return [Sidecar("1", "unexpected read")]; },
            (_, _) => { }, CancellationToken.None, 1).WaitAsync(Timeout);
        Assert.Equal(0, reads);
        Assert.Equal("new", Assert.Single(cached).Title);
    }

    [Fact]
    public async Task ReadRunningAcrossAnInvalidationIsNotStored()
    {
        var cache = new PostSidecarCache();
        const string author = @"C:\Library\Author (a2)";
        using var readStarted = new ManualResetEventSlim();
        using var releaseRead = new ManualResetEventSlim();

        var running = cache.GetOrReadAsync(
            [author],
            (_, _) =>
            {
                readStarted.Set();
                releaseRead.Wait(Timeout);
                return [Sidecar("1", "before the write")];
            },
            (_, _) => { }, CancellationToken.None, 1);
        Assert.True(readStarted.Wait(Timeout));

        // A sidecar was written meanwhile.
        cache.Invalidate();
        releaseRead.Set();
        await running.WaitAsync(Timeout);

        var reads = 0;
        var after = await cache.GetOrReadAsync(
            [author], (_, _) => { reads++; return [Sidecar("1", "after the write")]; },
            (_, _) => { }, CancellationToken.None, 1).WaitAsync(Timeout);
        Assert.Equal(1, reads);
        Assert.Equal("after the write", Assert.Single(after).Title);
    }

    [Fact]
    public async Task StoreReportsWrittenChangedAndDeletedSidecarsButNotNoOps()
    {
        using var directory = new TestDirectory();
        var author = Path.Combine(directory.Path, "Author (a3)");
        Directory.CreateDirectory(author);
        var store = new PostMetadataStore();
        var changed = new List<string>();
        store.SidecarsChanged += changed.Add;

        Assert.True(await store.WriteAsync(author, Sidecar("1", "first") with { LocalFileNames = ["a.png"] }));
        Assert.Equal(new[] { author }, changed);

        // Same fetch, nothing new: not written, not reported.
        Assert.False(await store.WriteAsync(author, Sidecar("1", "first") with { LocalFileNames = ["a.png"] }));
        Assert.Single(changed);

        Assert.Equal(
            SidecarUnbindResult.SidecarDeleted,
            await store.RemoveLocalFileNameAsync(author, "pixiv", "1", "a.png", shouldDeleteIfEmpty: true));
        Assert.Equal(2, changed.Count);

        Assert.Equal(
            SidecarUnbindResult.SidecarNotFound,
            await store.RemoveLocalFileNameAsync(author, "pixiv", "1", "a.png", shouldDeleteIfEmpty: true));
        Assert.False(store.Delete(author, "pixiv", "1"));
        Assert.Equal(2, changed.Count);
    }

    [Fact]
    public async Task InvalidationWiredToTheStoreDropsTheCacheOnImport()
    {
        using var directory = new TestDirectory();
        var author = Path.Combine(directory.Path, "Author (a4)");
        Directory.CreateDirectory(author);
        var store = new PostMetadataStore();
        var cache = new PostSidecarCache();
        store.SidecarsChanged += _ => cache.Invalidate();

        await store.WriteAsync(author, Sidecar("1", "first"));
        var before = await cache.GetOrReadAsync(store, [author], (_, _) => { }, CancellationToken.None, 1);
        Assert.Single(before);

        await store.WriteAsync(author, Sidecar("2", "imported later"));
        var after = await cache.GetOrReadAsync(store, [author], (_, _) => { }, CancellationToken.None, 1);
        Assert.Equal(2, after.Count);
    }
}
