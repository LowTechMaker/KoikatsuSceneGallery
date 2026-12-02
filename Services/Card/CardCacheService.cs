using System.Collections.Concurrent;
using System.Text.Json;
using KoikatsuSceneGallery.Helpers;
using SceneGallery.PluginCore;

namespace KoikatsuSceneGallery.Services;

public class CardCacheService : IDisposable
{
    private readonly string _cachePath;
    private readonly string _logPrefix;
    private readonly IAppLogger _logger;
    private readonly ConcurrentDictionary<string, CachedCardEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    // Thumbnail paths that arrived before their card's entry: on a cold scan a
    // visible card's thumbnail can be made before the scan adds the card here.
    // Folded into the entry when it is added; dropped with the card.
    private readonly ConcurrentDictionary<string, string> _pendingThumbnails = new(StringComparer.OrdinalIgnoreCase);

    private readonly DebouncedDiskPersistence _persistence;
    private readonly OperationDrain _operations = new();
    private readonly CacheLoadGate _loadGate = new();

    protected CardCacheService(IAppLogger logger, string cacheFileName, string logPrefix)
        : this(logger, Path.Combine(AppPaths.LocalFolder, cacheFileName), logPrefix,
            (path, serialize, report) => new DebouncedDiskPersistence(path, serialize, report))
    {
    }

    internal CardCacheService(
        IAppLogger logger,
        string cachePath,
        string logPrefix,
        Func<string, Action<Stream>, Action<Exception>, DebouncedDiskPersistence> createPersistence)
    {
        _logger = logger;
        _cachePath = cachePath;
        _logPrefix = logPrefix;
        _persistence = createPersistence(_cachePath,
            stream => JsonSerializer.Serialize(stream,
                new Dictionary<string, CachedCardEntry>(_cache, StringComparer.OrdinalIgnoreCase)),
            ex => _logger.LogError($"{_logPrefix}.Flush", ex, _cachePath));
    }

    private void EnsureLoaded()
    {
        _loadGate.EnsureLoaded(() =>
        {
            try
            {
                if (!File.Exists(_cachePath)) return false;
                using var stream = File.OpenRead(_cachePath);
                var data = JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(stream);
                if (data is null) return false;
                foreach (var (key, value) in data)
                    _cache[key] = value;
            }
            catch (Exception ex)
            {
                _logger.LogError($"{_logPrefix}.Load", ex, _cachePath);
            }
            return true;
        });
    }

    public Dictionary<string, CachedCardEntry> LoadAll()
    {
        _operations.TryRun(EnsureLoaded);
        return new Dictionary<string, CachedCardEntry>(_cache, StringComparer.OrdinalIgnoreCase);
    }

    public void UpdateAll(IReadOnlyDictionary<string, CachedCardEntry> entries)
    {
        _operations.TryRun(() =>
        {
            _cache.Clear();
            foreach (var (key, value) in entries)
                _cache[key] = WithPendingThumbnail(value);
            ScheduleSave();
        });
    }

    public void Add(CachedCardEntry entry)
    {
        _operations.TryRun(() =>
        {
            _cache[entry.FilePath] = WithPendingThumbnail(entry);
            ScheduleSave();
        });
    }

    public void Remove(string filePath)
    {
        _operations.TryRun(() =>
        {
            _pendingThumbnails.TryRemove(filePath, out _);
            if (_cache.TryRemove(filePath, out _))
                ScheduleSave();
        });
    }

    public void SetThumbnailPath(string filePath, string thumbnailPath)
    {
        _operations.TryRun(() =>
        {
            if (_cache.TryGetValue(filePath, out var existing))
            {
                _cache[filePath] = existing with { ThumbnailPath = thumbnailPath };
                ScheduleSave();
                return;
            }

            // No entry yet: keep the path for the entry the scan is about to add.
            _pendingThumbnails[filePath] = thumbnailPath;
            // The entry may have been added between the lookup and the line above.
            if (_cache.TryGetValue(filePath, out var added) && added.ThumbnailPath is null
                && _pendingThumbnails.TryRemove(filePath, out var pending))
            {
                _cache[filePath] = added with { ThumbnailPath = pending };
                ScheduleSave();
            }
        });
    }

    /// <summary>
    /// An entry without a thumbnail takes the path made for its card before it was
    /// added. An entry that brings its own path keeps it (it was checked on disk).
    /// </summary>
    private CachedCardEntry WithPendingThumbnail(CachedCardEntry entry)
    {
        if (!_pendingThumbnails.TryRemove(entry.FilePath, out var pending))
            return entry;
        return entry.ThumbnailPath is null ? entry with { ThumbnailPath = pending } : entry;
    }

    private void ScheduleSave() => _persistence.MarkDirty();

    internal Task StopAsync() => _operations.StopAsync();

    // Normal shutdown awaits StopAsync first. Direct disposal still defers persistence
    // until an already accepted synchronous mutation has left the service.
    public void Dispose()
    {
        var drained = StopAsync();
        if (drained.IsCompletedSuccessfully) _persistence.Dispose();
        else DisposeAfterDrainAsync(drained).Observe(_logger, $"{_logPrefix}.Dispose");
    }

    private async Task DisposeAfterDrainAsync(Task drained)
    {
        await drained.ConfigureAwait(false);
        _persistence.Dispose();
    }
}
