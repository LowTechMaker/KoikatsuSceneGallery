using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// One gallery's metadata pipeline: the scan coordinator, the refresh timer
/// that batches its UI updates, and the stop flag shutdown sets.
/// </summary>
/// <remarks>
/// The three metadata galleries held the coordinator and the timer as separate
/// fields and repeated the same lifecycle around them — start unless stopping,
/// queue unless stopping, stop the timer whenever the scan is cancelled, and
/// dispose both together. Only that lifecycle is shared.
///
/// Everything gallery specific stays with the caller: the coordinator is built
/// by the gallery (its own cache lookup, parser, apply and error mapping), and
/// the callbacks passed to <see cref="Start"/> and <see cref="Queue"/> keep each
/// gallery's filter policy — the scene gallery refreshes only when a metadata
/// filter is active, the other two refresh unconditionally.
///
/// Used from the owning UI dispatcher, like the members it replaces.
/// </remarks>
internal sealed class GalleryMetadataSession<TCard, TMetadata> : IDisposable
{
    private readonly MetadataScanCoordinator<TCard, TMetadata> _scan;
    private readonly GalleryMetadataRefresh _refresh;
    private readonly IAppLogger _logger;
    private readonly string _operationPrefix;
    private readonly Func<bool>? _isCacheLoaded;
    private readonly Func<CancellationToken, Task>? _preloadCacheAsync;
    private readonly CancellationTokenSource _stopCts = new();
    private bool _stopping;
    private int _startGeneration;
    private CancellationTokenSource? _preloadCts;
    private Task? _preloadTask;

    internal GalleryMetadataSession(
        MetadataScanCoordinator<TCard, TMetadata> scan,
        GalleryMetadataRefresh refresh,
        IAppLogger logger,
        string operationPrefix,
        Func<bool>? isCacheLoaded = null,
        Func<CancellationToken, Task>? preloadCacheAsync = null)
    {
        _scan = scan;
        _refresh = refresh;
        _logger = logger;
        _operationPrefix = operationPrefix;
        _isCacheLoaded = isCacheLoaded;
        _preloadCacheAsync = preloadCacheAsync;
        _scan.PendingCountChanged += count => PendingCountChanged?.Invoke(count);
    }

    internal event Action<int>? PendingCountChanged;

    /// <summary>Scans every card that still lacks metadata.</summary>
    internal void Start(IEnumerable<TCard> cards, Action onEmpty)
    {
        if (_stopping) return;
        var generation = ++_startGeneration;
        CancelPendingPreload();

        if (_preloadCacheAsync is null || _isCacheLoaded?.Invoke() == true)
        {
            _scan.Start(cards, onEmpty, _refresh.Start, OnCompleted)
                .Observe(_logger, _operationPrefix + ".ParseMetadata");
            return;
        }

        _preloadCts = CancellationTokenSource.CreateLinkedTokenSource(_stopCts.Token);
        var token = _preloadCts.Token;
        _preloadTask = StartAfterPreloadAsync(generation, cards, onEmpty, token);
        _preloadTask.Observe(_logger, _operationPrefix + ".PreloadMetadata");
    }

    /// <summary>Scans one card that arrived after the initial load.</summary>
    internal void Queue(TCard card, Action onCached)
    {
        if (_stopping) return;
        if (_preloadCacheAsync is null || _isCacheLoaded?.Invoke() == true)
        {
            _scan.Queue(card, onCached, OnCompleted)
                .Observe(_logger, _operationPrefix + ".ParseAddedCardMetadata");
            return;
        }

        QueueAfterPreloadAsync(card, onCached)
            .Observe(_logger, _operationPrefix + ".PreloadAddedCardMetadata");
    }

    /// <summary>
    /// Refuses further work and waits for parses already in flight. The flag is
    /// permanent: shutdown owns this, and a gallery that is never a shutdown
    /// participant simply never sets it.
    /// </summary>
    internal Task StopAsync()
    {
        _stopping = true;
        _startGeneration++;
        _stopCts.Cancel();
        CancelPendingPreload();
        _refresh.Stop();
        var scanStop = _scan.StopAsync(CancellationToken.None);
        return _preloadTask is { IsCompleted: false } preload
            ? StopCoreAsync(preload, scanStop)
            : scanStop;
    }

    /// <summary>Cancels the current scan without touching the pending count.</summary>
    internal void CancelScan()
    {
        _startGeneration++;
        CancelPendingPreload();
        _scan.Cancel();
    }

    /// <summary>
    /// Cancels the current scan, clears the pending count and stops the refresh
    /// timer. A later <see cref="Start"/> begins a fresh scan.
    /// </summary>
    internal void Suspend()
    {
        _startGeneration++;
        CancelPendingPreload();
        _scan.Cancel(resetCount: true);
        _refresh.Stop();
    }

    private void OnCompleted() => _refresh.Complete();

    private void CancelPendingPreload()
    {
        _preloadCts?.Cancel();
        _preloadCts?.Dispose();
        _preloadCts = null;
    }

    // Must resume on the owning UI thread before touching _startGeneration or _scan.
    private async Task StartAfterPreloadAsync(
        int generation,
        IEnumerable<TCard> cards,
        Action onEmpty,
        CancellationToken token)
    {
        try
        {
            await _preloadCacheAsync!(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            // A broken or unreadable metadata cache must not stop the scan: without
            // the cache every card is parsed from its file, which is slower but complete.
            _logger.LogError(_operationPrefix + ".PreloadMetadataFailed", ex);
        }

        if (_stopping || generation != _startGeneration || token.IsCancellationRequested)
            return;

        _scan.Start(cards, onEmpty, _refresh.Start, OnCompleted)
            .Observe(_logger, _operationPrefix + ".ParseMetadata");
    }

    // Must resume on the owning UI thread before touching _scan.
    private async Task QueueAfterPreloadAsync(TCard card, Action onCached)
    {
        try
        {
            await _preloadCacheAsync!(_stopCts.Token);
        }
        catch (OperationCanceledException) when (_stopCts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            // As in StartAfterPreloadAsync: parse the added card without the cache.
            _logger.LogError(_operationPrefix + ".PreloadMetadataFailed", ex);
        }

        if (_stopping)
            return;

        _scan.Queue(card, onCached, OnCompleted)
            .Observe(_logger, _operationPrefix + ".ParseAddedCardMetadata");
    }

    private static async Task StopCoreAsync(Task preload, Task scanStop)
    {
        try
        {
            await preload.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        await scanStop.ConfigureAwait(false);
    }

    public void Dispose()
    {
        _startGeneration++;
        _stopCts.Cancel();
        CancelPendingPreload();
        _stopCts.Dispose();
        _scan.Dispose();
        _refresh.Dispose();
    }
}
