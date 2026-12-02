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
internal sealed class PostSidecarCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, IReadOnlyList<PostSidecarSummary>> _byDirectory =
        new(StringComparer.OrdinalIgnoreCase);
    private Task? _inFlightRefresh;

    public void Invalidate()
    {
        lock (_gate)
            _byDirectory.Clear();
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
        lock (_gate)
            _inFlightRefresh = tcs.Task;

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

            lock (_gate)
            {
                foreach (var (directory, summaries) in projected)
                    _byDirectory[directory] = summaries;
            }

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
        lock (_gate)
        {
            foreach (var directory in uniqueDirs)
            {
                if (_byDirectory.TryGetValue(directory, out var cached))
                    combined.AddRange(cached);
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

            lock (_gate)
            {
                foreach (var (directory, summaries) in projected)
                    _byDirectory[directory] = summaries;
            }
        }

        return combined;
    }
}
