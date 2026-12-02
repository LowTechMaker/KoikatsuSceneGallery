using System.Text.Json;
using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services;

/// <summary>What a post sidecar says about the post, beyond its rating: for the home page's tiles.</summary>
internal sealed record ScenePostInfo(string? Title, IReadOnlyList<(string Name, string? Translated)> Tags);

/// <summary>
/// Reads and atomically persists the startup scene-posts snapshot (<c>scene_posts.json</c>)
/// only when its resolved ratings, titles, or tags actually changed.
/// </summary>
internal static class ScenePostsSnapshotStore
{
    private const int SnapshotVersion = 1;

    private sealed record SnapshotPost(int R, string? T, List<string?[]>? G);
    private sealed record Snapshot(int V, Dictionary<string, SnapshotPost> Posts);

    public static (Dictionary<string, int> Ratings, Dictionary<string, ScenePostInfo> Posts)? Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            return null;

        using var stream = File.OpenRead(path);
        var snapshot = JsonSerializer.Deserialize<Snapshot>(stream);
        if (snapshot is not { V: SnapshotVersion, Posts: { } stored })
            return null;

        var ratings = new Dictionary<string, int>(stored.Count, StringComparer.OrdinalIgnoreCase);
        var posts = new Dictionary<string, ScenePostInfo>(stored.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, post) in stored)
        {
            ratings[key] = post.R;
            posts[key] = new ScenePostInfo(
                post.T,
                [.. (post.G ?? [])
                    .Where(tag => tag.Length > 0 && tag[0] is not null)
                    .Select(tag => (tag[0]!, tag.Length > 1 ? tag[1] : null))]);
        }

        return (ratings, posts);
    }

    public static bool SameContent(
        IReadOnlyDictionary<string, int>? leftRatings,
        IReadOnlyDictionary<string, ScenePostInfo>? leftPosts,
        IReadOnlyDictionary<string, int> rightRatings,
        IReadOnlyDictionary<string, ScenePostInfo> rightPosts)
    {
        if (leftRatings is null || leftPosts is null)
            return false;
        if (leftRatings.Count != rightRatings.Count || leftPosts.Count != rightPosts.Count)
            return false;

        foreach (var (key, rating) in rightRatings)
        {
            if (!leftRatings.TryGetValue(key, out var previousRating) || previousRating != rating)
                return false;
        }

        foreach (var (key, info) in rightPosts)
        {
            if (!leftPosts.TryGetValue(key, out var previousInfo))
                return false;
            if (!string.Equals(previousInfo.Title, info.Title, StringComparison.Ordinal))
                return false;
            if (!TagsEqual(previousInfo.Tags, info.Tags))
                return false;
        }

        return true;
    }

    public static async Task<bool> SaveIfChangedAsync(
        string path,
        IReadOnlyDictionary<string, int> ratings,
        IReadOnlyDictionary<string, ScenePostInfo> posts,
        IReadOnlyDictionary<string, int>? previousRatings,
        IReadOnlyDictionary<string, ScenePostInfo>? previousPosts,
        CancellationToken cancellationToken = default,
        Func<bool>? stillCurrent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(ratings);
        ArgumentNullException.ThrowIfNull(posts);

        if (SameContent(previousRatings, previousPosts, ratings, posts))
            return false;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var writeLock = PathWriteLock.For(path);
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Checked under the write lock: a save that a newer one superseded while
            // it waited must not land after it and put older content back.
            if (stillCurrent is not null && !stillCurrent())
                return false;

            var stored = new Dictionary<string, SnapshotPost>(ratings.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, rating) in ratings)
            {
                var info = posts.GetValueOrDefault(key);
                stored[key] = new SnapshotPost(
                    rating,
                    info?.Title,
                    info is null ? null : [.. info.Tags.Select(tag => new[] { tag.Name, tag.Translated })]);
            }

            await AtomicFileReplace.WriteAsync(
                path,
                (stream, ct) => JsonSerializer.SerializeAsync(
                    stream,
                    new Snapshot(SnapshotVersion, stored),
                    options: null,
                    cancellationToken: ct),
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            writeLock.Release();
        }
    }

    private static bool TagsEqual(
        IReadOnlyList<(string Name, string? Translated)> left,
        IReadOnlyList<(string Name, string? Translated)> right)
    {
        if (left.Count != right.Count)
            return false;

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Name, right[i].Name, StringComparison.Ordinal)
                || !string.Equals(left[i].Translated, right[i].Translated, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
}
