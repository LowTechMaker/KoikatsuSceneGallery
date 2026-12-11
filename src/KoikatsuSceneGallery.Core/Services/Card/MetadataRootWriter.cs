using System.Text.Json;
using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Serializes and atomically persists a hidden metadata root JSON document under
/// the target file's <see cref="PathWriteLock"/>.
/// </summary>
internal static class MetadataRootWriter
{
    public static async Task WriteAsync<TDocument>(
        string path,
        Func<TDocument> createDocument,
        JsonSerializerOptions jsonOptions,
        CancellationToken cancellationToken)
    {
        var writeLock = PathWriteLock.For(path);
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var document = createDocument();
            var metadataDirectory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(metadataDirectory);
            FileVisibility.MarkHiddenOnWindows(metadataDirectory);
            await AtomicJsonFile.WriteAsync(path, document, jsonOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }
}
