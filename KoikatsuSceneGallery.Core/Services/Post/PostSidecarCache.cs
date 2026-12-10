using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

internal sealed record PostSidecarSummary(
    string ProviderId,
    string ArtworkId,
    DateTimeOffset FetchedAt,
    int Rating,
    string? Title,
    IReadOnlyList<(string Name, string? TranslatedName)> Tags)
{
    public static PostSidecarSummary FromDocument(PostMetadataDocument doc) => new(
        doc.ProviderId,
        doc.ArtworkId,
        doc.FetchedAt,
        doc.Rating,
        doc.Title,
        [.. (doc.Tags ?? []).Select(t => (t.Name, t.TranslatedName))]);
}

/// <summary>
/// Shares parsed per-directory sidecar summaries between <see cref="SceneRatingResolver"/>
/// and <see cref="TagCloudService"/> so startup does not read all sidecars twice.
/// </summary>
/// <remarks>
/// Every read takes a stamp when it starts. Its result is written back only if no
/// read that started later has already stored that directory, and only if the cache
/// was not invalidated after it started: a slow read that began earlier can never
/// replace newer content, and nothing read before a sidecar write survives it.
/// </remarks>
internal sealed class PostSidecarCache
{
    private readonly record struct Entry(long Stamp, IReadOnlyList<PostSidecarSummary> Summaries);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _byDirectory =
        new(StringComparer.OrdinalIgnoreCase);
    private Task? _inFlightRefresh;
    private long _nextStamp;
    // Reads stamped at or below this started before the last invalidation.
    private long _invalidatedAt;

    /// <summary>Drops every cached directory; reads already running will not store what they read.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _invalidatedAt = ++_nextStamp;
            _byDirectory.Clear();
        }
    }

    private long BeginRead()
    {
        lock (_gate)
            return ++_nextStamp;
    }

    private void Store(long stamp, Dictionary<string, IReadOnlyList<PostSidecarSummary>> projected)
    {
        lock (_gate)
        {
            if (stamp <= _invalidatedAt)
                return;
            foreach (var (directory, summaries) in projected)
            {
                if (_byDirectory.TryGetValue(directory, out var existing) && existing.Stamp > stamp)
                    continue;
                _byDirectory[directory] = new Entry(stamp, summaries);
            }
        }
    }

    public Task<List<PostSidecarSummary>> RefreshDirectoriesAsync(
        PostMetadataStore store,
        IReadOnlyList<string> directories,
        Action<string, Exception> onDirectoryError,
        CancellationToken token,
        int maxDegreeOfParallelism)
    {
        ArgumentNullException.ThrowIfNull(store);
        return RefreshDirectoriesAsync(
            directories,
            (directory, ct) => store.ReadAll(directory, ct),
            onDirectoryError,
            token,
            maxDegreeOfParallelism);
    }

    public async Task<List<PostSidecarSummary>> RefreshDirectoriesAsync(
        IReadOnlyList<string> directories,
        Func<string, CancellationToken, IReadOnlyList<PostMetadataDocument>> readDirectory,
        Action<string, Exception> onDirectoryError,
        CancellationToken token,
        int maxDegreeOfParallelism)
    {
        ArgumentNullException.ThrowIfNull(directories);
        ArgumentNullException.ThrowIfNull(readDirectory);
        ArgumentNullException.ThrowIfNull(onDirectoryError);
        token.ThrowIfCancellationRequested();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long stamp;
        lock (_gate)
        {
            _inFlightRefresh = tcs.Task;
            stamp = ++_nextStamp;
        }

        try
        {
            var byDir = await Task.Run(() => PostSidecarBatchReader.ReadByDirectory(
                directories, readDirectory, onDirectoryError, token, maxDegreeOfParallelism), token)
                .ConfigureAwait(false);

            var projected = new Dictionary<string, IReadOnlyList<PostSidecarSummary>>(
                byDir.Count, StringComparer.OrdinalIgnoreCase);
            var combined = new List<PostSidecarSummary>();
            foreach (var (directory, docs) in byDir)
            {
                var summaries = docs.Select(PostSidecarSummary.FromDocument).ToArray();
                projected[directory] = summaries;
                combined.AddRange(summaries);
            }

            Store(stamp, projected);
            return combined;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inFlightRefresh, tcs.Task))
                    _inFlightRefresh = null;
            }
            tcs.TrySetResult();
        }
    }

    public Task<List<PostSidecarSummary>> GetOrReadAsync(
        PostMetadataStore store,
        IReadOnlyList<string> directories,
        Action<string, Exception> onDirectoryError,
        CancellationToken token,
        int maxDegreeOfParallelism)
    {
        ArgumentNullException.ThrowIfNull(store);
        return GetOrReadAsync(
            directories,
            (directory, ct) => store.ReadAll(directory, ct),
            onDirectoryError,
            token,
            maxDegreeOfParallelism);
    }

    public async Task<List<PostSidecarSummary>> GetOrReadAsync(
        IReadOnlyList<string> directories,
        Func<string, CancellationToken, IReadOnlyList<PostMetadataDocument>> readDirectory,
        Action<string, Exception> onDirectoryError,
        CancellationToken token,
        int maxDegreeOfParallelism)
    {
        ArgumentNullException.ThrowIfNull(directories);
        ArgumentNullException.ThrowIfNull(readDirectory);
        ArgumentNullException.ThrowIfNull(onDirectoryError);
        token.ThrowIfCancellationRequested();

        var uniqueDirs = directories
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (uniqueDirs.Length == 0)
            return [];

        while (true)
        {
            Task? pending;
            lock (_gate)
                pending = _inFlightRefresh;

            if (pending is not null && !pending.IsCompleted)
            {
                await pending.WaitAsync(token).ConfigureAwait(false);
                continue;
            }

            break;
        }

        var combined = new List<PostSidecarSummary>();
        var missing = new List<string>();
        var stamp = BeginRead();
        lock (_gate)
        {
            foreach (var directory in uniqueDirs)
            {
                if (_byDirectory.TryGetValue(directory, out var cached))
                    combined.AddRange(cached.Summaries);
                else
                    missing.Add(directory);
            }
        }

        if (missing.Count > 0)
        {
            var byDir = await Task.Run(() => PostSidecarBatchReader.ReadByDirectory(
                missing, readDirectory, onDirectoryError, token, maxDegreeOfParallelism), token)
                .ConfigureAwait(false);

            var projected = new Dictionary<string, IReadOnlyList<PostSidecarSummary>>(
                byDir.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (directory, docs) in byDir)
            {
                var summaries = docs.Select(PostSidecarSummary.FromDocument).ToArray();
                projected[directory] = summaries;
                combined.AddRange(summaries);
            }

            Store(stamp, projected);
        }

        return combined;
    }

    /// <summary>
    /// Returns a point-in-time map of every cached sidecar keyed by
    /// <see cref="GalleryGrouping.GetKey"/> without touching disk.
    /// </summary>
    public IReadOnlyDictionary<string, PostSidecarSummary> SnapshotByPostKey()
    {
        var byKey = new Dictionary<string, PostSidecarSummary>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var entry in _byDirectory.Values)
            {
                foreach (var summary in entry.Summaries)
                {
                    if (string.IsNullOrWhiteSpace(summary.ProviderId)
                        || string.IsNullOrWhiteSpace(summary.ArtworkId))
                        continue;

                    var key = GalleryGrouping.GetKey(string.Empty, summary.ProviderId, summary.ArtworkId);
                    if (!byKey.TryGetValue(key, out var existing) || summary.FetchedAt > existing.FetchedAt)
                        byKey[key] = summary;
                }
            }
        }
        return byKey;
    }
}
