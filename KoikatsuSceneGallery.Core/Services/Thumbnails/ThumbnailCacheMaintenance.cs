namespace KoikatsuSceneGallery.Services;

public readonly record struct ThumbnailCacheUsage(long FileCount, long Bytes);
public readonly record struct ThumbnailCacheClearResult(long DeletedCount, long FailedCount);
public readonly record struct ThumbnailCacheEvictionResult(long DeletedCount, long DeletedBytes);

/// <summary>Maintains the top-level JPEG files used by the thumbnail cache.</summary>
public static class ThumbnailCacheMaintenance
{
    public static ThumbnailCacheUsage Measure(string folder, CancellationToken cancellationToken = default)
    {
        long count = 0, bytes = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.jpg"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    bytes += new FileInfo(path).Length;
                    count++;
                }
                catch (FileNotFoundException) { } // A concurrent clear can remove a file.
            }
        }
        catch (DirectoryNotFoundException) { }
        return new(count, bytes);
    }

    public static ThumbnailCacheClearResult Clear(string folder,
        Action<Exception, string>? reportFailure = null, CancellationToken cancellationToken = default)
    {
        long deleted = 0, failed = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.jpg"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    File.Delete(path);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    reportFailure?.Invoke(ex, path);
                }
            }
        }
        catch (DirectoryNotFoundException) { }
        return new(deleted, failed);
    }

    public static ThumbnailCacheClearResult SweepOrphanTempFiles(string folder, TimeSpan minAge,
        Action<Exception, string>? reportFailure = null, CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow - minAge;
        long deleted = 0, failed = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.tmp"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.LastWriteTimeUtc > cutoff)
                        continue;

                    File.Delete(path);
                    deleted++;
                }
                catch (FileNotFoundException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    reportFailure?.Invoke(ex, path);
                }
            }
        }
        catch (DirectoryNotFoundException) { }
        return new(deleted, failed);
    }

    public static ThumbnailCacheEvictionResult EnforceSizeLimit(string folder, long maxBytes,
        Action<Exception, string>? reportFailure = null, CancellationToken cancellationToken = default)
    {
        if (maxBytes < 0)
            maxBytes = 0;

        var entries = new List<(string Path, long Length, DateTime LastUsedUtc)>();
        long totalBytes = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.jpg"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                        continue;

                    var length = info.Length;
                    var lastAccess = info.LastAccessTimeUtc;
                    var lastWrite = info.LastWriteTimeUtc;
                    var lastUsed = lastAccess > lastWrite ? lastAccess : lastWrite;
                    entries.Add((path, length, lastUsed));
                    totalBytes += length;
                }
                catch (FileNotFoundException) { }
            }
        }
        catch (DirectoryNotFoundException)
        {
            return default;
        }

        if (totalBytes <= maxBytes)
            return default;

        entries.Sort(static (a, b) =>
        {
            var cmp = a.LastUsedUtc.CompareTo(b.LastUsedUtc);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Path, b.Path);
        });

        long deletedCount = 0, deletedBytes = 0;
        foreach (var entry in entries)
        {
            if (totalBytes <= maxBytes)
                break;

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Delete(entry.Path);
                deletedCount++;
                deletedBytes += entry.Length;
                totalBytes -= entry.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                reportFailure?.Invoke(ex, entry.Path);
            }
        }

        return new(deletedCount, deletedBytes);
    }
}
