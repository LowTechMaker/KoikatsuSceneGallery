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

    // Cache files that failed to decode on screen; regenerated on their next request.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _undecodable =
        new(StringComparer.OrdinalIgnoreCase);

    // Source cards that could not be decoded this session, keyed by path and write
    // time: on an HDD every retry is a seek and a multi-MB read for nothing. A card
    // rewritten on disk gets a new write time, hence a new key, and is tried again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _badSources =
        new(StringComparer.OrdinalIgnoreCase);

    private static string SourceKey(string filePath, DateTime dateModified) =>
        $"{dateModified.Ticks}|{filePath}";

    /// <summary>Whether this source card failed to decode earlier this session at this write time.</summary>
    internal bool IsKnownBadSource(string filePath, DateTime dateModified) =>
        _badSources.ContainsKey(SourceKey(filePath, dateModified));

    /// <summary>
    /// The whole cache changed under the cards (cleared, trimmed, or moved): every
    /// thumbnail path a card holds may now point at nothing. Raised on the caller's thread.
    /// </summary>
    public event Action? CacheInvalidated;

    /// <summary>
    /// One cache file failed to decode (see <see cref="ReportUndecodable"/>). Raised on
    /// the caller's thread with the cache file's path.
    /// </summary>
    public event Action<string>? ThumbnailFileFailed;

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
        _undecodable.Clear();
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

    /// <summary>
    /// A cache JPG that failed to decode on screen. It is no longer trusted: the next
    /// request regenerates it (an atomic overwrite, not a delete, since a decode can
    /// also fail on a passing lock), and <see cref="ThumbnailFileFailed"/> tells the
    /// galleries to drop the path from their cards so that request happens.
    /// Safe from any thread.
    /// </summary>
    public void ReportUndecodable(string cachePath)
    {
        if (string.IsNullOrWhiteSpace(cachePath))
            return;

        // The shared bitmap cache also shows pictures that are not thumbnails (post
        // previews, launcher art); only files in the active cache folder are ours.
        // Remove reports false for anything outside it.
        if (!_index.Remove(cachePath) && !IsInCacheFolder(cachePath))
            return;

        _undecodable.TryAdd(cachePath, 0);
        ThumbnailFileFailed?.Invoke(cachePath);
    }

    public string? TryGetCachedPath(SceneCard card) =>
        TryGetCachedPath(card.FilePath, card.DateModified);

    public string? TryGetCachedPath(string filePath, DateTime dateModified)
    {
        var snapshot = _index.Capture();
        var cacheKey = FileVersionCacheKey.Compute(filePath, dateModified);
        var cachePath = _index.GetCachePath(snapshot, cacheKey);
        return InspectCachedFile(snapshot, cachePath) == CachedFileState.Usable ? cachePath : null;
    }

    /// <summary>
    /// Looks for an existing, complete cache JPG off the calling thread and marks it
    /// verified. Never opens the source card, so the cost is one small cache-file
    /// read; returns null when the thumbnail still has to be generated.
    /// </summary>
    public Task<string?> ProbeCachedPathAsync(
        string filePath,
        DateTime dateModified,
        CancellationToken cancellationToken = default)
    {
        var verified = TryGetVerifiedCachedPath(filePath, dateModified);
        if (verified is not null)
            return Task.FromResult<string?>(verified);

        // A locked or untrusted file reads as "not here yet"; InspectCachedFile never
        // deletes one it could not read.
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TryGetCachedPath(filePath, dateModified);
        }, cancellationToken);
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
        // Past this point a failure is the cache write's (disk full, a locked cache
        // folder), not the source card's, and must not mark the card bad.
        var decoded = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = _index.Capture();
            var folder = snapshot.Folder;
            var cacheKey = FileVersionCacheKey.Compute(filePath, dateModified);
            var cachePath = _index.GetCachePath(snapshot, cacheKey);

            switch (InspectCachedFile(snapshot, cachePath))
            {
                case CachedFileState.Usable:
                    return cachePath;
                case CachedFileState.Unreadable:
                    // Locked for now (antivirus, indexer, a replace in progress). Its
                    // content is unknown, so neither delete it nor pay for the source
                    // PNG; the next request for the card looks again.
                    return null;
            }

            if (IsKnownBadSource(filePath, dateModified))
                return null;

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
            {
                _badSources.TryAdd(SourceKey(filePath, dateModified), 0);
                return null;
            }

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

            decoded = true;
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
            // A file that could not be opened (gone, locked by the game or a copy)
            // may well open next time; a file that opened and would not decode will not.
            if (!decoded && ex is not (IOException or UnauthorizedAccessException))
                _badSources.TryAdd(SourceKey(filePath, dateModified), 0);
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
        _undecodable.Clear();
        var result = await Task.Run(() => ThumbnailCacheMaintenance.Clear(folder,
                (ex, file) => _logger.LogError("Thumbnail.Delete", ex, file), cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        _index.Clear();
        _undecodable.Clear();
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
            _undecodable.Clear();
            CacheInvalidated?.Invoke();
        }

        return result;
    }

    private bool IsInCacheFolder(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            return directory is not null
                && string.Equals(
                    ThumbnailCacheIndex.NormalizeFolder(directory),
                    _index.Folder,
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private enum CachedFileState
    {
        /// <summary>Complete and trusted: show it.</summary>
        Usable,
        /// <summary>Missing, confirmed incomplete (deleted), or failed to decode: generate it.</summary>
        Regenerate,
        /// <summary>Could not be read right now: leave the file and the source alone.</summary>
        Unreadable,
    }

    /// <summary>
    /// Deletes a cache file only when its bytes were read and a JPEG marker is
    /// missing. A file that could not be opened (a sharing violation) is never
    /// deleted: an antivirus scan or an atomic replace in progress looks the same.
    /// </summary>
    private CachedFileState InspectCachedFile(ThumbnailCacheIndex.Snapshot snapshot, string cachePath)
    {
        switch (JpegCacheFile.Inspect(cachePath))
        {
            case JpegCacheFileState.Complete:
                if (_undecodable.ContainsKey(cachePath))
                {
                    // Its markers are fine but it failed to decode on screen: rewrite
                    // it (atomically, over the old one) rather than show it again.
                    _index.Remove(cachePath);
                    return CachedFileState.Regenerate;
                }
                _index.MarkVerified(snapshot, cachePath);
                return CachedFileState.Usable;
            case JpegCacheFileState.Incomplete:
                _index.Remove(cachePath);
                TryDeleteFile("Thumbnail.DeleteInvalidCache", cachePath);
                return CachedFileState.Regenerate;
            case JpegCacheFileState.Unreadable:
                _index.Remove(cachePath);
                return CachedFileState.Unreadable;
            default:
                _index.Remove(cachePath);
                return CachedFileState.Regenerate;
        }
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
        _undecodable.TryRemove(cachePath, out _);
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
