using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class PostSidecarCacheTests
{
    private static PostMetadataDocument Sidecar(
        string provider,
        string artworkId,
        int rating,
        string title,
        DateTimeOffset fetchedAt,
        params (string Name, string? Translated)[] tags)
        => new(
            PostMetadataDocument.CurrentSchemaVersion,
            provider,
            artworkId,
            "Author",
            "author-1",
            title,
            null,
            rating,
            [.. tags.Select(t => new PostMetadataTag(t.Name, t.Translated))],
            fetchedAt);

    [Fact]
    public async Task BatchReaderReadsDirectoriesInParallelAndSkipsFailures()
    {
        using var dir = new TestDirectory();
        var store = new PostMetadataStore();
        var authorDirs = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            var authorDir = Path.Combine(dir.Path, $"Author {i} (a{i})");
            Directory.CreateDirectory(authorDir);
            authorDirs.Add(authorDir);
            await store.WriteAsync(
                authorDir,
                Sidecar("pixiv", $"post-{i}", 1, $"Title {i}", DateTimeOffset.UnixEpoch.AddMinutes(i), ($"tag{i}", null)));
        }

        // A path that is not a directory is ignored gracefully by PostMetadataStore.ReadAll.
        var nonDirPath = Path.Combine(dir.Path, "broken");
        File.WriteAllText(nonDirPath, "not a directory");
        authorDirs.Add(nonDirPath);

        var logged = new List<string>();
        var docs = PostSidecarBatchReader.ReadAll(
            store,
            authorDirs,
            (failedDir, _) =>
            {
                lock (logged)
                    logged.Add(failedDir);
            },
            CancellationToken.None,
            maxDegreeOfParallelism: 3);

        Assert.Equal(6, docs.Count);
        Assert.Empty(logged);

        // When reading a directory throws (other than OperationCanceledException),
        // BatchReader invokes onDirectoryError and still returns the remaining directories.
        var failingDir = Path.Combine(dir.Path, "throws");
        var byDir = PostSidecarBatchReader.ReadByDirectory(
            [.. authorDirs, failingDir],
            (directory, ct) =>
            {
                if (string.Equals(directory, failingDir, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("simulated read failure");
                return store.ReadAll(directory, ct);
            },
            (failedDir, _) =>
            {
                lock (logged)
                    logged.Add(failedDir);
            },
            CancellationToken.None,
            maxDegreeOfParallelism: 3);

        Assert.Equal(6, byDir.Values.Sum(list => list.Count));
        Assert.Single(logged, failingDir);
    }

    [Fact]
    public void BatchReaderHonorsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            PostSidecarBatchReader.ReadAll(
                new PostMetadataStore(),
                ["a", "b"],
                (_, _) => { },
                cts.Token,
                maxDegreeOfParallelism: 2));
    }

    [Fact]
    public async Task CacheSharesParsedSummariesAcrossConsumersUntilRefreshed()
    {
        using var dir = new TestDirectory();
        var store = new PostMetadataStore();
        var author1 = Path.Combine(dir.Path, "Author 1 (a1)");
        var author2 = Path.Combine(dir.Path, "Author 2 (a2)");
        Directory.CreateDirectory(author1);
        Directory.CreateDirectory(author2);

        await store.WriteAsync(author1, Sidecar("pixiv", "100", 0, "First", DateTimeOffset.UnixEpoch, ("cute", "可愛")));
        await store.WriteAsync(author2, Sidecar("pixiv", "200", 1, "Second", DateTimeOffset.UnixEpoch, ("cool", null)));

        var readDirs = new List<string>();
        var cache = new PostSidecarCache();
        IReadOnlyList<PostMetadataDocument> ReadDir(string directory, CancellationToken ct)
        {
            lock (readDirs)
                readDirs.Add(directory);
            return store.ReadAll(directory, ct);
        }

        var first = await cache.GetOrReadAsync([author1], ReadDir, (_, _) => { }, CancellationToken.None, 2);
        Assert.Single(first);
        Assert.Equal([author1], readDirs);

        // Second consumer asks for author1 (cached) + author2 (new): only author2 hits disk.
        readDirs.Clear();
        var second = await cache.GetOrReadAsync([author1, author2], ReadDir, (_, _) => { }, CancellationToken.None, 2);
        Assert.Equal(2, second.Count);
        Assert.Equal([author2], readDirs);

        // Refresh updates disk state and overwrites cached summaries.
        await store.WriteAsync(author1, Sidecar("pixiv", "101", 1, "Added", DateTimeOffset.UnixEpoch.AddHours(1), ("newtag", null)));
        readDirs.Clear();
        var refreshed = await cache.RefreshDirectoriesAsync([author1], ReadDir, (_, _) => { }, CancellationToken.None, 2);
        Assert.Equal(2, refreshed.Count);
        Assert.Equal([author1], readDirs);

        // TagCloud consumer sees the refreshed summary without hitting disk again.
        readDirs.Clear();
        var afterRefresh = await cache.GetOrReadAsync([author1, author2], ReadDir, (_, _) => { }, CancellationToken.None, 2);
        Assert.Empty(readDirs);
        Assert.Equal(3, afterRefresh.Count);

        var tagGroups = TagCloudAggregator.Aggregate(afterRefresh);
        var tags = Assert.Single(tagGroups).Tags;
        Assert.Contains(tags, t => t.Name == "newtag");
        Assert.Contains(tags, t => t.Name == "cute" && t.TranslatedName == "可愛");
    }

    [Fact]
    public async Task ScenePostsSnapshotStoreSavesOnlyWhenContentChanges()
    {
        using var dir = new TestDirectory();
        var path = Path.Combine(dir.Path, "scene_posts.json");

        var ratings = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["post:pixiv:1"] = 18,
        };
        var posts = new Dictionary<string, ScenePostInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["post:pixiv:1"] = new("Title", [("tag1", "譯1")]),
        };

        var wroteFirst = await ScenePostsSnapshotStore.SaveIfChangedAsync(path, ratings, posts, null, null);
        Assert.True(wroteFirst);
        var firstStamp = File.GetLastWriteTimeUtc(path);

        await Task.Delay(30);
        var wroteSame = await ScenePostsSnapshotStore.SaveIfChangedAsync(path, ratings, posts, ratings, posts);
        Assert.False(wroteSame);
        Assert.Equal(firstStamp, File.GetLastWriteTimeUtc(path));

        var updatedPosts = new Dictionary<string, ScenePostInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["post:pixiv:1"] = new("Title Updated", [("tag1", "譯1")]),
        };
        var wroteChanged = await ScenePostsSnapshotStore.SaveIfChangedAsync(path, ratings, updatedPosts, ratings, posts);
        Assert.True(wroteChanged);

        var loaded = ScenePostsSnapshotStore.Load(path);
        Assert.NotNull(loaded);
        Assert.Equal(18, loaded!.Value.Ratings["post:pixiv:1"]);
        Assert.Equal("Title Updated", loaded.Value.Posts["post:pixiv:1"].Title);
        Assert.Equal(("tag1", "譯1"), Assert.Single(loaded.Value.Posts["post:pixiv:1"].Tags));
    }
}
