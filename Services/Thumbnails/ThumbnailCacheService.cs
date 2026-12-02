using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using Windows.Graphics.Imaging;

namespace KoikatsuSceneGallery.Services;

public class ThumbnailCacheService
{
    public const long DefaultMaxCacheBytes = 2L * 1024 * 1024 * 1024;
    public static readonly TimeSpan DefaultOrphanTempMinAge = TimeSpan.FromHours(1);

    private const int ThumbnailWidth = 300;
    private volatile string _cacheFolder;
    private readonly ThumbnailCacheIndex _index;
    private readonly IAppLogger _logger;

    public event Action? CacheInvalidated;

    public string CacheFolder => _cacheFolder;

    public long CacheGeneration => _index.Generation;

    public static string DefaultCacheFolder =>
        Path.Combine(AppPaths.LocalFolder, AppFiles.ThumbnailCacheFolder);

    public ThumbnailCacheService(IAppLogger logger, string? cacheFolder = null)
    {
        _logger = logger;
        _cacheFolder = string.IsNullOrWhiteSpace(cacheFolder) ? DefaultCacheFolder : cacheFolder;
        Directory.CreateDirectory(_cacheFolder);
        _index = new ThumbnailCacheIndex(_cacheFolder);
    }

    public void SetCacheFolder(string path)
    {
        var nextFolder = string.IsNullOrWhiteSpace(path) ? DefaultCacheFolder : path;
        Directory.CreateDirectory(nextFolder);
        var normalizedNext = ThumbnailCacheIndex.NormalizeFolder(nextFolder);
        if (string.Equals(_index.Folder, normalizedNext, StringComparison.OrdinalIgnoreCase))
        {
            _cacheFolder = nextFolder;
            return;
        }

        _cacheFolder = nextFolder;
        _index.SetFolder(nextFolder);
        CacheInvalidated?.Invoke();
    }

    /// <summary>
    /// Non-blocking in-memory lookup for UI callers: returns the cached path only if it
    /// has already been verified complete in the active cache index. Never touches disk.
    /// </summary>
    public string? TryGetVerifiedCachedPath(SceneCard card) =>
        TryGetVerifiedCachedPath(card.FilePath, card.DateModified);

    /// <summary>
    /// Non-blocking in-memory lookup for UI callers: returns the cached path only if it
    /// has already been verified complete in the active cache index. Never touches disk.
    /// </summary>
    public string? TryGetVerifiedCachedPath(string filePath, DateTime dateModified)
    {
        var cacheKey = FileVersionCacheKey.Compute(filePath, dateModified);
        return _index.TryGetVerifiedPath(cacheKey);
    }

    public void InvalidateVerifiedPath(string cachePath) =>
        _index.Remove(cachePath);

    public string? TryGetCachedPath(SceneCard card) =>
        TryGetCachedPath(card.FilePath, card.DateModified);

    public string? TryGetCachedPath(string filePath, DateTime dateModified)
    {
        var snapshot = _index.Capture();
        var cacheKey = FileVersionCacheKey.Compute(filePath, dateModified);
        var cachePath = _index.GetCachePath(snapshot, cacheKey);
        return GetUsableCachePath(snapshot, cachePath);
    }

    public Task<string?> EnsureThumbnailAsync(
        SceneCard card,
        CancellationToken cancellationToken = default) =>
        EnsureThumbnailAsync(card.FilePath, card.DateModified, cancellationToken);

    public async Task<string?> EnsureThumbnailAsync(
        string filePath,
        DateTime dateModified,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = _index.Capture();
            var folder = snapshot.Folder;
            var cacheKey = FileVersionCacheKey.Compute(filePath, dateModified);
            var cachePath = _index.GetCachePath(snapshot, cacheKey);

            var existingCachePath = GetUsableCachePath(snapshot, cachePath);
            if (existingCachePath is not null)
                return existingCachePath;

            using var sourceStream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                bufferSize: 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var randomAccessStream = sourceStream.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(randomAccessStream)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var originalWidth = decoder.PixelWidth;
            var originalHeight = decoder.PixelHeight;
            if (originalWidth == 0 || originalHeight == 0)
                return null;

            var scale = (double)ThumbnailWidth / originalWidth;
            var scaledHeight = Math.Max(1u, (uint)(originalHeight * scale));

            var transform = new BitmapTransform
            {
                ScaledWidth = ThumbnailWidth,
                ScaledHeight = scaledHeight,
                InterpolationMode = BitmapInterpolationMode.Linear
            };

            var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            return await WriteJpegAtomicallyAsync(
                    snapshot,
                    folder,
                    cachePath,
                    ThumbnailWidth,
                    scaledHeight,
                    decoder.DpiX,
                    decoder.DpiY,
                    pixels.DetachPixelData(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("Thumbnail.GenerateImage", ex, filePath);
            return null;
        }
    }

    public Task<ThumbnailCacheUsage> GetCacheUsageAsync(CancellationToken cancellationToken = default)
    {
        var folder = _cacheFolder;
        return Task.Run(() => ThumbnailCacheMaintenance.Measure(folder, cancellationToken), cancellationToken);
    }

    public async Task<ThumbnailCacheClearResult> ClearCacheAsync(CancellationToken cancellationToken = default)
    {
        var folder = _cacheFolder;
        _index.Clear();
        var result = await Task.Run(() => ThumbnailCacheMaintenance.Clear(folder,
                (ex, file) => _logger.LogError("Thumbnail.Delete", ex, file), cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        _index.Clear();
        CacheInvalidated?.Invoke();
        return result;
    }

    public Task<ThumbnailCacheClearResult> SweepOrphanTempFilesAsync(CancellationToken cancellationToken = default) =>
        SweepOrphanTempFilesAsync(DefaultOrphanTempMinAge, cancellationToken);

    public Task<ThumbnailCacheClearResult> SweepOrphanTempFilesAsync(
        TimeSpan minAge,
        CancellationToken cancellationToken = default)
    {
        var folder = _cacheFolder;
        return Task.Run(() => ThumbnailCacheMaintenance.SweepOrphanTempFiles(folder, minAge,
            (ex, file) => _logger.LogError("Thumbnail.SweepTemp", ex, file), cancellationToken), cancellationToken);
    }

    public async Task<ThumbnailCacheEvictionResult> EnforceSizeLimitAsync(
        long maxBytes = DefaultMaxCacheBytes,
        CancellationToken cancellationToken = default)
    {
        var folder = _cacheFolder;
        var result = await Task.Run(() => ThumbnailCacheMaintenance.EnforceSizeLimit(folder, maxBytes,
                (ex, file) => _logger.LogError("Thumbnail.Evict", ex, file), cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        if (result.DeletedCount > 0)
        {
            _index.Clear();
            CacheInvalidated?.Invoke();
        }

        return result;
    }

    private string? GetUsableCachePath(ThumbnailCacheIndex.Snapshot snapshot, string cachePath)
    {
        if (!File.Exists(cachePath))
        {
            _index.Remove(cachePath);
            return null;
        }

        if (JpegCacheFile.IsComplete(cachePath))
        {
            _index.MarkVerified(snapshot, cachePath);
            return cachePath;
        }

        _index.Remove(cachePath);
        TryDeleteFile("Thumbnail.DeleteInvalidCache", cachePath);
        return null;
    }

    private async Task<string?> WriteJpegAtomicallyAsync(
        ThumbnailCacheIndex.Snapshot snapshot,
        string folder,
        string cachePath,
        uint width,
        uint height,
        double dpiX,
        double dpiY,
        byte[] pixelData,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        byte[] jpegBytes;
        using (var encoded = new MemoryStream())
        {
            using (var outputStream = encoded.AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(
                        BitmapEncoder.JpegEncoderId,
                        outputStream)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    width,
                    height,
                    dpiX,
                    dpiY,
                    pixelData);
                await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(false);
                jpegBytes = encoded.ToArray();
            }
        }

        if (!JpegCacheFile.IsComplete(jpegBytes))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        await AtomicFileReplace.WriteAsync(
                cachePath,
                (stream, ct) => stream.WriteAsync(jpegBytes, ct).AsTask(),
                cancellationToken)
            .ConfigureAwait(false);

        _index.MarkVerified(snapshot, cachePath);
        return cachePath;
    }

    private void TryDeleteFile(string operation, string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(operation, ex, filePath);
        }
    }
}
