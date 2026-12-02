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
                _cache[key] = value;
            ScheduleSave();
        });
    }

    public void Add(CachedCardEntry entry)
    {
        _operations.TryRun(() =>
        {
            _cache[entry.FilePath] = entry;
            ScheduleSave();
        });
    }

    public void Remove(string filePath)
    {
        _operations.TryRun(() =>
        {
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
            }
        });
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
