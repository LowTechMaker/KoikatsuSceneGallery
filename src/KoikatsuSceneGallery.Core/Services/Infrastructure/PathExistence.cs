namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Disk existence and cleanup helpers kept in Core so ViewModels perform no
/// direct synchronous <see cref="File"/> or <see cref="Directory"/> I/O on the UI thread.
/// </summary>
public static class PathExistence
{
    public static bool FileExists(string path) => File.Exists(path);

    public static IReadOnlyList<string> FilterExistingFiles(IEnumerable<string> paths)
        => paths.Where(File.Exists).ToList();

    public static Task<HashSet<string>> MissingFilesAsync(
        IEnumerable<string> paths,
        CancellationToken cancellationToken = default)
    {
        var snapshot = paths as string[] ?? paths.ToArray();
        return Task.Run(() =>
        {
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in snapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(path))
                    missing.Add(path);
            }
            return missing;
        }, cancellationToken);
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static Task DeleteDirectoryInBackgroundAsync(string path)
        => Task.Run(() => TryDeleteDirectory(path));
}
