using System.Text.Json;

namespace KoikatsuSceneGallery.Services;

// Callers own directory creation, write locks, schema/options and logical mutations.
internal static class AtomicJsonFile
{
    public static Task WriteAsync<T>(
        string path,
        T document,
        JsonSerializerOptions options,
        CancellationToken cancellationToken)
        => WriteAsync(path, document, options, cancellationToken, move: null);

    internal static Task WriteAsync<T>(
        string path,
        T document,
        JsonSerializerOptions options,
        CancellationToken cancellationToken,
        Action<string, string>? move,
        int maxAttempts = AtomicFileReplace.DefaultMaxAttempts,
        TimeSpan? initialDelay = null)
        => AtomicFileReplace.WriteAsync(
            path,
            (stream, ct) => JsonSerializer.SerializeAsync(stream, document, options, ct),
            cancellationToken,
            writeThrough: true,
            maxAttempts: maxAttempts,
            initialDelay: initialDelay,
            move: move);
}
