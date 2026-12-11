using System.Collections.Concurrent;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Reads post sidecar directories with bounded parallelism so large libraries do
/// not serialize thousands of JSON reads or flood the thread pool.
/// </summary>
internal static class PostSidecarBatchReader
{
    public static List<PostMetadataDocument> ReadAll(
        PostMetadataStore store,
        IReadOnlyList<string> directories,
        Action<string, Exception> onDirectoryError,
        CancellationToken token,
        int maxDegreeOfParallelism)
    {
        var byDirectory = ReadByDirectory(store, directories, onDirectoryError, token, maxDegreeOfParallelism);
        var documents = new List<PostMetadataDocument>();
        foreach (var docs in byDirectory.Values)
            documents.AddRange(docs);
        return documents;
    }

    public static Dictionary<string, IReadOnlyList<PostMetadataDocument>> ReadByDirectory(
        PostMetadataStore store,
        IReadOnlyList<string> directories,
        Action<string, Exception> onDirectoryError,
        CancellationToken token,
        int maxDegreeOfParallelism)
    {
        ArgumentNullException.ThrowIfNull(store);
        return ReadByDirectory(
            directories,
            (directory, ct) => store.ReadAll(directory, ct),
            onDirectoryError,
            token,
            maxDegreeOfParallelism);
    }

    public static Dictionary<string, IReadOnlyList<PostMetadataDocument>> ReadByDirectory(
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

        if (directories.Count == 0)
            return new Dictionary<string, IReadOnlyList<PostMetadataDocument>>(StringComparer.OrdinalIgnoreCase);

        var uniqueDirs = directories
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (uniqueDirs.Length == 0)
            return new Dictionary<string, IReadOnlyList<PostMetadataDocument>>(StringComparer.OrdinalIgnoreCase);

        var result = new Dictionary<string, IReadOnlyList<PostMetadataDocument>>(
            uniqueDirs.Length, StringComparer.OrdinalIgnoreCase);
        var mergeLock = new Lock();

        Parallel.ForEach(
            Partitioner.Create(uniqueDirs, EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, maxDegreeOfParallelism),
                CancellationToken = token,
            },
            () => new List<(string Directory, IReadOnlyList<PostMetadataDocument> Docs)>(),
            (directory, _, local) =>
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    local.Add((directory, readDirectory(directory, token)));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    onDirectoryError(directory, ex);
                }
                return local;
            },
            local =>
            {
                if (local.Count == 0)
                    return;
                lock (mergeLock)
                {
                    foreach (var (directory, docs) in local)
                        result[directory] = docs;
                }
            });

        return result;
    }
}
