using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// Snapshot saves are fire-and-forget; one that a newer save superseded while it
/// waited for the write lock must not land afterwards and put older content back.
/// </summary>
public sealed class ScenePostsSnapshotOrderingTests
{
    private static Dictionary<string, int> Ratings(int rating) =>
        new(StringComparer.OrdinalIgnoreCase) { ["post:pixiv:1"] = rating };

    private static Dictionary<string, ScenePostInfo> Posts(string title) =>
        new(StringComparer.OrdinalIgnoreCase) { ["post:pixiv:1"] = new ScenePostInfo(title, []) };

    [Fact]
    public async Task SupersededSaveDoesNotWrite()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "scene_posts.json");

        var written = await ScenePostsSnapshotStore.SaveIfChangedAsync(
            path, Ratings(1), Posts("old"), null, null, stillCurrent: () => false);

        Assert.False(written);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task OlderSaveArrivingAfterANewerOneLeavesTheNewerContent()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "scene_posts.json");
        long latest = 0;
        var older = ++latest;
        var newer = ++latest;

        Assert.True(await ScenePostsSnapshotStore.SaveIfChangedAsync(
            path, Ratings(2), Posts("new"), null, null, stillCurrent: () => latest == newer));
        Assert.False(await ScenePostsSnapshotStore.SaveIfChangedAsync(
            path, Ratings(1), Posts("old"), null, null, stillCurrent: () => latest == older));

        var loaded = ScenePostsSnapshotStore.Load(path);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Value.Ratings["post:pixiv:1"]);
        Assert.Equal("new", loaded.Value.Posts["post:pixiv:1"].Title);
    }

    [Fact]
    public async Task CancelledSaveThrowsAndLeavesNoFile()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.Path, "scene_posts.json");
        using var shutdown = new CancellationTokenSource();
        shutdown.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ScenePostsSnapshotStore.SaveIfChangedAsync(path, Ratings(1), Posts("t"), null, null, shutdown.Token));
        Assert.False(File.Exists(path));
    }
}
