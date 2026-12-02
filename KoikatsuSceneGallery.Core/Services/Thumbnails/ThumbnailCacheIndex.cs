using System.Collections.Concurrent;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Thread-safe, lock-free-read index of thumbnail cache paths verified complete on disk.
/// UI callers read <see cref="TryGetVerifiedPath"/> without touching the filesystem or acquiring
/// any lock; background verification and thumbnail encoding populate it via <see cref="Snapshot"/>.
/// </summary>
public sealed class ThumbnailCacheIndex
{
    public sealed class Snapshot
    {
        internal Snapshot(string folder, long generation)
        {
            Folder = folder;
            Generation = generation;
        }

        public string Folder { get; }
        public long Generation { get; }
        internal ConcurrentDictionary<string, byte> Verified { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Lock _swapLock = new();
    private Snapshot _current;
    private long _generation = 1;

    public ThumbnailCacheIndex(string folder)
    {
        _current = new Snapshot(NormalizeFolder(folder), _generation);
    }

    public long Generation => Volatile.Read(ref _current).Generation;

    public string Folder => Volatile.Read(ref _current).Folder;

    public int VerifiedCount => Volatile.Read(ref _current).Verified.Count;

    public Snapshot Capture() => Volatile.Read(ref _current);

    public string GetCachePath(Snapshot snapshot, string cacheKey)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Path.Combine(snapshot.Folder, $"{cacheKey}.jpg");
    }

    /// <summary>
    /// Returns the cached path only if it has already been verified complete in the active
    /// snapshot. Never touches disk and never blocks on a lock.
    /// </summary>
    public string? TryGetVerifiedPath(string cacheKey)
    {
        if (string.IsNullOrWhiteSpace(cacheKey))
            return null;

        var snapshot = Volatile.Read(ref _current);
        var fileName = $"{cacheKey}.jpg";
        return snapshot.Verified.ContainsKey(fileName)
            ? Path.Combine(snapshot.Folder, fileName)
            : null;
    }

    public void MarkVerified(Snapshot snapshot, string cachePath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(cachePath))
            return;

        if (!ReferenceEquals(Volatile.Read(ref _current), snapshot))
            return;

        if (!TryExtractFileName(snapshot.Folder, cachePath, out var fileName))
            return;

        snapshot.Verified.TryAdd(fileName, 0);
    }

    public void MarkVerified(string cachePath) =>
        MarkVerified(Volatile.Read(ref _current), cachePath);

    public bool Remove(string cachePath)
    {
        if (string.IsNullOrWhiteSpace(cachePath))
            return false;

        var snapshot = Volatile.Read(ref _current);
        return TryExtractFileName(snapshot.Folder, cachePath, out var fileName)
               && snapshot.Verified.TryRemove(fileName, out _);
    }

    public long Clear()
    {
        lock (_swapLock)
        {
            var nextGeneration = ++_generation;
            var next = new Snapshot(_current.Folder, nextGeneration);
            Volatile.Write(ref _current, next);
            return nextGeneration;
        }
    }

    public long SetFolder(string folder)
    {
        var normalized = NormalizeFolder(folder);
        lock (_swapLock)
        {
            var nextGeneration = ++_generation;
            var next = new Snapshot(normalized, nextGeneration);
            Volatile.Write(ref _current, next);
            return nextGeneration;
        }
    }

    internal static string NormalizeFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var full = Path.GetFullPath(folder);
        var root = Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool TryExtractFileName(string activeFolder, string cachePath, out string fileName)
    {
        fileName = "";
        var directory = Path.GetDirectoryName(Path.GetFullPath(cachePath));
        if (string.IsNullOrEmpty(directory))
            return false;

        var root = Path.GetPathRoot(directory);
        var normalizedDirectory = string.Equals(directory, root, StringComparison.OrdinalIgnoreCase)
            ? directory
            : directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.Equals(normalizedDirectory, activeFolder, StringComparison.OrdinalIgnoreCase))
            return false;

        var name = Path.GetFileName(cachePath);
        if (string.IsNullOrEmpty(name))
            return false;

        fileName = name;
        return true;
    }
}
