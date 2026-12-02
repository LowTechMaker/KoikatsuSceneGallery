using KoikatsuSceneGallery.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Shared bounded LRU cache of decoded <see cref="BitmapImage"/> instances for UI surfaces
/// (<c>LibraryBrowser</c>, <c>LauncherPage</c> scene wall, <c>HomePanel</c>, <c>HomeFeatured</c>).
/// Call <see cref="GetOrCreate"/> from the UI thread; invalidations from background disk-cache
/// maintenance synchronize lock-free on the next UI-thread lookup or dispatched callback.
/// </summary>
public sealed class ThumbnailBitmapCache : IDisposable
{
    private readonly record struct CacheKey(string UriKey, int DecodePixelWidth, DecodePixelType DecodePixelType);

    private sealed class CacheKeyComparer : IEqualityComparer<CacheKey>
    {
        public static readonly CacheKeyComparer Instance = new();

        public bool Equals(CacheKey x, CacheKey y) =>
            x.DecodePixelWidth == y.DecodePixelWidth
            && x.DecodePixelType == y.DecodePixelType
            && StringComparer.OrdinalIgnoreCase.Equals(x.UriKey, y.UriKey);

        public int GetHashCode(CacheKey obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.UriKey),
                obj.DecodePixelWidth,
                (int)obj.DecodePixelType);
    }

    private const int MaxPrewarmBatch = 64;

    private readonly ThumbnailCacheService _diskCache;
    private readonly IAppLogger _logger;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly BoundedLruCache<CacheKey, BitmapImage> _cache;
    // Prewarm reads stop when the app closes, not only when the viewport moves on.
    private readonly CancellationToken _shutdownToken;
    private long _targetGeneration;
    private long _observedGeneration;
    private int _disposed;

    public ThumbnailBitmapCache(
        ThumbnailCacheService diskCache,
        IAppLogger logger,
        DispatcherQueue? dispatcherQueue = null,
        int capacity = AppLimits.ThumbnailBitmapCacheCapacity,
        CancellationToken shutdownToken = default)
    {
        _shutdownToken = shutdownToken;
        _diskCache = diskCache;
        _logger = logger;
        _dispatcherQueue = dispatcherQueue;
        _cache = new BoundedLruCache<CacheKey, BitmapImage>(capacity, CacheKeyComparer.Instance);
        _diskCache.CacheInvalidated += Invalidate;
    }

    public int Count => _cache.Count;

    public bool Contains(
        Uri? uri,
        int decodePixelWidth,
        DecodePixelType decodePixelType = DecodePixelType.Physical)
    {
        if (uri is null || Volatile.Read(ref _disposed) != 0)
            return false;

        SyncInvalidation();
        var uriKey = uri.IsFile ? uri.LocalPath : uri.AbsoluteUri;
        return _cache.TryPeek(new CacheKey(uriKey, decodePixelWidth, decodePixelType), out _);
    }

    public void PrewarmDiskCached(
        IReadOnlyList<(Uri Uri, int DecodePixelWidth)> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0
            || Volatile.Read(ref _disposed) != 0
            || cancellationToken.IsCancellationRequested
            || _shutdownToken.IsCancellationRequested)
        {
            return;
        }

        SyncInvalidation();

        List<(CacheKey Key, Uri Uri)>? candidates = null;
        HashSet<CacheKey>? seen = null;
        foreach (var (uri, decodePixelWidth) in items)
        {
            if (!uri.IsFile)
                continue;

            var key = new CacheKey(uri.LocalPath, decodePixelWidth, DecodePixelType.Physical);
            if (_cache.TryGet(key, out _))
                continue;

            seen ??= new HashSet<CacheKey>(CacheKeyComparer.Instance);
            if (!seen.Add(key))
                continue;

            candidates ??= [];
            candidates.Add((key, uri));
            if (candidates.Count >= MaxPrewarmBatch)
                break;
        }

        if (candidates is null || candidates.Count == 0)
            return;

        var ordered = ThumbnailDiskOrder.OrderByFilePath(candidates, static item => item.Uri.LocalPath);
        var expectedGeneration = _observedGeneration;
        PrewarmBatchAsync(ordered, expectedGeneration, cancellationToken).Observe(_logger, "Thumbnail.Prewarm");
    }

    private async Task PrewarmBatchAsync(
        IReadOnlyList<(CacheKey Key, Uri Uri)> candidates,
        long expectedGeneration,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(() =>
            {
                foreach (var (key, uri) in candidates)
                {
                    if (cancellationToken.IsCancellationRequested
                        || _shutdownToken.IsCancellationRequested
                        || Volatile.Read(ref _disposed) != 0
                        || Volatile.Read(ref _targetGeneration) != expectedGeneration)
                    {
                        return;
                    }

                    var path = uri.LocalPath;
                    byte[] bytes;
                    try
                    {
                        bytes = File.ReadAllBytes(path);
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        // Gone (cleared or trimmed): the cards holding it must make it again.
                        _diskCache.ReportUndecodable(path);
                        continue;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Locked for now; its content is unknown, so only stop trusting it.
                        _diskCache.InvalidateVerifiedPath(path);
                        continue;
                    }

                    if (!JpegCacheFile.IsComplete(bytes))
                    {
                        _diskCache.ReportUndecodable(path);
                        continue;
                    }

                    if (cancellationToken.IsCancellationRequested
                        || _shutdownToken.IsCancellationRequested
                        || Volatile.Read(ref _disposed) != 0
                        || Volatile.Read(ref _targetGeneration) != expectedGeneration)
                    {
                        return;
                    }

                    if (_dispatcherQueue is { } dispatcher)
                    {
                        dispatcher.TryEnqueue(() =>
                            InstallPrewarmedBitmap(key, uri, bytes, expectedGeneration, cancellationToken));
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void InstallPrewarmedBitmap(
        CacheKey key,
        Uri uri,
        byte[] bytes,
        long expectedGeneration,
        CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0
            || cancellationToken.IsCancellationRequested
            || _shutdownToken.IsCancellationRequested)
            return;

        SyncInvalidation();
        if (_observedGeneration != expectedGeneration)
            return;

        if (_cache.TryGet(key, out _))
            return;

        var image = new BitmapImage();
        if (key.DecodePixelWidth > 0)
        {
            image.DecodePixelWidth = key.DecodePixelWidth;
            image.DecodePixelType = key.DecodePixelType;
        }

        _cache.Set(key, image);
        DecodeIntoBitmapAsync(image, key, uri, bytes).Observe(_logger, "Thumbnail.PrewarmDecode");
    }

    private async Task DecodeIntoBitmapAsync(BitmapImage image, CacheKey key, Uri uri, byte[] bytes)
    {
        try
        {
            using var memory = new MemoryStream(bytes, writable: false);
            using var stream = memory.AsRandomAccessStream();
            await image.SetSourceAsync(stream);
        }
        catch (Exception ex)
        {
            _logger.LogError("Thumbnail.PrewarmDecode", ex, uri.LocalPath);
            if (Volatile.Read(ref _disposed) == 0)
            {
                _cache.RemoveIf(key, current => ReferenceEquals(current, image));
                if (uri.IsFile)
                    _diskCache.ReportUndecodable(uri.LocalPath);
            }
        }
    }

    public BitmapImage? GetOrCreate(
        string? filePath,
        int decodePixelWidth,
        DecodePixelType decodePixelType = DecodePixelType.Physical,
        string logOperation = "Thumbnail.BitmapCache")
    {
        if (string.IsNullOrWhiteSpace(filePath) || Volatile.Read(ref _disposed) != 0)
            return null;

        try
        {
            return GetOrCreate(new Uri(filePath), decodePixelWidth, decodePixelType);
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            _logger.LogError(logOperation, ex, filePath);
            return null;
        }
    }

    public BitmapImage? GetOrCreate(
        Uri? uri,
        int decodePixelWidth,
        DecodePixelType decodePixelType = DecodePixelType.Physical)
    {
        if (uri is null || Volatile.Read(ref _disposed) != 0)
            return null;

        SyncInvalidation();

        var uriKey = uri.IsFile ? uri.LocalPath : uri.AbsoluteUri;
        var key = new CacheKey(uriKey, decodePixelWidth, decodePixelType);
        if (_cache.TryGet(key, out var existing))
            return existing;

        var image = new BitmapImage();
        if (decodePixelWidth > 0)
        {
            image.DecodePixelWidth = decodePixelWidth;
            image.DecodePixelType = decodePixelType;
        }

        RoutedEventHandler? onOpened = null;
        ExceptionRoutedEventHandler? onFailed = null;
        onOpened = (_, _) =>
        {
            image.ImageOpened -= onOpened;
            image.ImageFailed -= onFailed;
        };
        onFailed = (_, _) =>
        {
            image.ImageOpened -= onOpened;
            image.ImageFailed -= onFailed;
            if (Volatile.Read(ref _disposed) == 0)
            {
                _cache.RemoveIf(key, current => ReferenceEquals(current, image));
                // Missing or undecodable: the galleries drop the path from their cards
                // (ThumbnailFileFailed) so the next request makes the thumbnail again.
                if (uri.IsFile)
                    _diskCache.ReportUndecodable(uri.LocalPath);
            }
        };

        image.ImageOpened += onOpened;
        image.ImageFailed += onFailed;
        image.UriSource = uri;
        _cache.Set(key, image);
        return image;
    }

    public void Invalidate()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        Interlocked.Increment(ref _targetGeneration);
        if (_dispatcherQueue is null)
            return;

        if (_dispatcherQueue.HasThreadAccess)
        {
            SyncInvalidation();
            return;
        }

        _dispatcherQueue.TryEnqueue(() =>
        {
            if (Volatile.Read(ref _disposed) == 0)
                SyncInvalidation();
        });
    }

    public void Clear()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (_dispatcherQueue is not null && !_dispatcherQueue.HasThreadAccess)
        {
            Invalidate();
            return;
        }

        _cache.Clear();
        _observedGeneration = Volatile.Read(ref _targetGeneration);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _diskCache.CacheInvalidated -= Invalidate;
        if (_dispatcherQueue is null || _dispatcherQueue.HasThreadAccess)
        {
            _cache.Clear();
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() => _cache.Clear());
        }
    }

    private void SyncInvalidation()
    {
        var target = Volatile.Read(ref _targetGeneration);
        if (target == _observedGeneration)
            return;

        _cache.Clear();
        _observedGeneration = target;
    }
}
