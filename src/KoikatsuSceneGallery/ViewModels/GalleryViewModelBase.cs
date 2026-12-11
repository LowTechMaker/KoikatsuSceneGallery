using System.Collections;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.WinUI.Collections;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.ViewModels;

public enum SortOption
{
    Name,
    DateModified,
    DateAdded,
    FileSize,
    Shuffle,
    LastUsed
}

public static class ShuffleConstants
{
    public const int PoolSize = AppLimits.ShufflePool;
}

public abstract partial class GalleryViewModelBase : ObservableObject
{
    protected string[] _searchKeywords = [];
    protected bool _resolutionFilterEnabled;
    protected HashSet<string> _allowedResolutions = [];
    protected bool HasResolutionFilter => _resolutionFilterEnabled && _allowedResolutions.Count > 0;

    private int _shuffleDisplayCount;
    private readonly GalleryShuffleQueue _shuffle = new(ShuffleConstants.PoolSize);

    protected CancellationTokenSource? _thumbnailCts;
    protected CancellationTokenSource? _loadCts;
    protected readonly Dictionary<string, string> _thumbnailPathCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ThumbnailPriorityScheduler _thumbnailScheduler;
    private readonly ThumbnailPriorityScheduler? _cacheProbeScheduler;
    private readonly Dictionary<string, ThumbnailRequest> _thumbnailRequests =
        new(StringComparer.OrdinalIgnoreCase);
    // Cache-only probes look for an existing 300px JPG and never open the
    // source card, so they may run while the user is still scrolling.
    private readonly Dictionary<string, ThumbnailRequest> _thumbnailProbes =
        new(StringComparer.OrdinalIgnoreCase);
    // Cards whose probe found no cache file in this cache generation; they wait
    // for the settled, path-ordered generation pass instead of probing again.
    private readonly HashSet<string> _thumbnailProbeMisses = new(StringComparer.OrdinalIgnoreCase);
    // Cache files reported broken from any thread, folded into one UI-thread pass.
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _brokenThumbnailFiles = new();
    private int _brokenThumbnailFlushQueued;

    /// <summary>
    /// Cards lost thumbnail paths that no longer lead to a usable file (the cache was
    /// cleared, trimmed or moved, or a file failed to decode). Raised on the UI thread;
    /// a shown browser asks for its visible thumbnails again.
    /// </summary>
    public event Action? ThumbnailsInvalidated;
    private long _thumbnailSession;
    private long _thumbnailCacheGeneration;

    protected readonly DispatcherQueue _dispatcherQueue;
    protected readonly IList _cardsSource;
    private readonly NotificationBatcher _isEmptyNotifications;

    internal Func<IDisposable>? DeferExternalNotifications { get; set; }

    public AdvancedCollectionView CardsView { get; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShuffleMode))]
    public partial SortOption SelectedSort { get; set; } = SortOption.DateModified;

    [ObservableProperty]
    public partial bool SortAscending { get; set; } = false;

    public bool IsShuffleMode => SelectedSort == SortOption.Shuffle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; set; }

    public bool IsEmpty => !IsLoading && CardsView.Count == 0;

    [ObservableProperty]
    public partial bool ShowFileNames { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneratingThumbnails))]
    public partial int PendingThumbnailCount { get; set; }

    public bool IsGeneratingThumbnails => PendingThumbnailCount > 0;

    public event Action? CardsReloaded;
    public event Action? ViewRefreshed;

    protected abstract bool CardPassesFilter(object card);
    protected abstract void ApplyFilter();

    protected TCard? GetRandomVisibleCard<TCard>() where TCard : CardBase
    {
        if (CardsView.Count == 0) return null;
        return CardsView[Random.Shared.Next(CardsView.Count)] as TCard;
    }

    protected void OnResolutionFilterChanged(bool enabled, HashSet<string> resolutions)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            _resolutionFilterEnabled = enabled;
            _allowedResolutions = resolutions;
            if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
            ApplyFilter();
        });
    }

    public virtual bool MatchesBrowseCard(CardBase card, IReadOnlyList<string> keywords)
        => GallerySearch.Matches(card.FilePath, (card as IAuthorOwner)?.Author?.Name, keywords);

    protected GalleryViewModelBase(
        IList cardsSource,
        ThumbnailPriorityScheduler thumbnailScheduler,
        ThumbnailPriorityScheduler? cacheProbeScheduler = null)
    {
        _cardsSource = cardsSource;
        _thumbnailScheduler = thumbnailScheduler;
        _cacheProbeScheduler = cacheProbeScheduler;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _isEmptyNotifications = new(() => OnPropertyChanged(nameof(IsEmpty)));
        CardsView = new AdvancedCollectionView(cardsSource, true);
        if (cardsSource is INotifyCollectionChanged observable)
            observable.CollectionChanged += (_, _) => _isEmptyNotifications.Notify();
        ApplySort();
    }

    /// <summary>
    /// Where a card came from, as opposed to what it contains. Shared by every
    /// gallery whose cards can carry an author, and session-only like the other
    /// browser filters.
    /// </summary>
    [ObservableProperty]
    public partial CardOriginSelection OriginFilter { get; set; }

    protected bool HasOriginFilter => !OriginFilter.IsAll;

    // Also where "not for me" cards drop out: every gallery's filter and every
    // scoped browser already ask this one question about a card, so hiding
    // them here hides them everywhere at once.
    protected bool OriginPasses(object? card)
        => (!HasHiddenFilter || card is not CardBase known || !IsHiddenCard!(known.FilePath))
           && (!HasOriginFilter || CardOriginQuery.Passes(CardOrigin.ProviderIdOf(card), OriginFilter));

    /// <summary>
    /// Whether the user marked the card at this path "not for me". Set once by
    /// the app; null (in tests, say) means nothing is ever hidden.
    /// </summary>
    public Func<string, bool>? IsHiddenCard { get; set; }

    /// <summary>Session-only, like the other browser filters: off shows hidden cards again.</summary>
    [ObservableProperty]
    public partial bool ShowHiddenCards { get; set; }

    protected bool HasHiddenFilter => IsHiddenCard is not null && !ShowHiddenCards;

    /// <summary>Library-wide author or tag filter picked from the search menu or a redirect.</summary>
    [ObservableProperty]
    public partial LibraryFacetFilter? FacetFilter { get; set; }

    protected bool HasFacetFilter => FacetFilter is not null;

    protected bool FacetPasses(CardBase card)
        => FacetFilter is null || FacetFilter.Matches(card);

    partial void OnFacetFilterChanged(LibraryFacetFilter? value)
    {
        if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
        ApplyFilter();
    }

    partial void OnShowHiddenCardsChanged(bool value)
    {
        if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
        ApplyFilter();
    }

    /// <summary>
    /// A card's hidden flag changed. Safe from any thread; does nothing while
    /// hidden cards are being shown anyway.
    /// </summary>
    public void RefreshHiddenCards() => _dispatcherQueue.TryEnqueue(() =>
    {
        if (HasHiddenFilter) ApplyFilter();
    });

    partial void OnOriginFilterChanged(CardOriginSelection value)
    {
        if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchKeywords = value.Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).ToArray();
        if (IsShuffleMode) { BuildShuffleQueue(); ApplySort(); }
        ApplyFilter();
    }

    partial void OnSelectedSortChanged(SortOption value)
    {
        if (value == SortOption.Shuffle)
            BuildShuffleQueue();
        else
            ClearShuffleState();
        ApplySort();
        ApplyFilter();
    }

    partial void OnSortAscendingChanged(bool value) => ApplySort();

    public void SetShuffleDisplayCount(int count)
    {
        if (_shuffleDisplayCount == count) return;
        _shuffleDisplayCount = count;
        if (IsShuffleMode) ApplyFilter();
    }

    public void Reshuffle()
    {
        AdvanceShuffleQueue();
        ApplySort();
        ApplyFilter();
    }

    protected void ApplySort()
    {
        using (CardsView.DeferRefresh())
        {
            CardsView.SortDescriptions.Clear();
            if (SelectedSort == SortOption.Shuffle)
            {
                CardsView.SortDescriptions.Add(
                    new SortDescription(SortDirection.Ascending, _shuffle.Comparer));
                return;
            }
            var direction = SortAscending ? SortDirection.Ascending : SortDirection.Descending;
            string propertyName = SelectedSort switch
            {
                SortOption.Name => nameof(CardBase.FileName),
                SortOption.DateModified => nameof(CardBase.DateModified),
                SortOption.DateAdded => nameof(CardBase.DateCreated),
                SortOption.FileSize => nameof(CardBase.FileSize),
                _ => nameof(CardBase.FileName)
            };
            CardsView.SortDescriptions.Add(new SortDescription(propertyName, direction));
        }
    }

    protected void BuildShuffleQueue() => _shuffle.Build(_cardsSource, CardPassesFilter);

    private void AdvanceShuffleQueue() =>
        _shuffle.Advance(_cardsSource, CardPassesFilter, _shuffleDisplayCount);

    private void ClearShuffleState() => _shuffle.Clear();

    protected bool TryApplyShuffleFilter()
    {
        if (!IsShuffleMode) return false;

        var displaySet = _shuffle.GetDisplaySet(_shuffleDisplayCount);

        CardsView.Filter = item => displaySet.Contains(item);
        RefreshFilterAndNotify();
        return true;
    }

    /// <summary>
    /// Requests a thumbnail using the existing per-card request lifecycle. Call on the UI thread.
    /// <paramref name="tryGetVerifiedPath"/> must perform a non-blocking in-memory lookup (no disk I/O
    /// on the UI thread); unverified files are checked and encoded off the UI thread by
    /// <paramref name="generateAsync"/>. The generator receives the request-owned cancellation token.
    /// <paramref name="onGenerated"/> runs only for a non-null generated path before UI dispatch
    /// (never for cache hits); its exceptions use the same logging and completion path as generation failures.
    /// </summary>
    /// <summary>
    /// Resolves a thumbnail from in-memory caches only without touching disk or
    /// enqueueing background thumbnail generation. Call on the UI thread.
    /// </summary>
    protected bool TryResolveMemoryCachedThumbnailCore<TCard>(
        TCard card,
        Func<TCard, string?> tryGetVerifiedPath,
        long cacheGeneration = 0) where TCard : CardBase
    {
        if (cacheGeneration != _thumbnailCacheGeneration)
        {
            _thumbnailPathCache.Clear();
            _thumbnailProbeMisses.Clear();
            _thumbnailCacheGeneration = cacheGeneration;
        }

        if (card.HasThumbnail) return true;
        if (_thumbnailPathCache.TryGetValue(card.FilePath, out var cached))
        {
            card.ThumbnailPath = cached;
            return true;
        }

        var verifiedCached = tryGetVerifiedPath(card);
        if (verifiedCached is not null)
        {
            _thumbnailPathCache[card.FilePath] = verifiedCached;
            card.ThumbnailPath = verifiedCached;
            return true;
        }

        return false;
    }

    protected void RequestThumbnailCore<TCard>(
        TCard card,
        ThumbnailWorkPriority priority,
        Func<TCard, string?> tryGetVerifiedPath,
        Func<TCard, CancellationToken, Task<string?>> generateAsync,
        IAppLogger logger,
        string logPrefix,
        Action<TCard, string>? onGenerated = null,
        long cacheGeneration = 0,
        Func<TCard, CancellationToken, Task<string?>>? probeCachedAsync = null) where TCard : CardBase
    {
        if (TryResolveMemoryCachedThumbnailCore(card, tryGetVerifiedPath, cacheGeneration))
            return;

        if (priority == ThumbnailWorkPriority.CachedOnly)
        {
            if (probeCachedAsync is not null)
                RequestCachedThumbnailProbe(card, probeCachedAsync, logger, logPrefix);
            return;
        }

        if (!TryBeginThumbnailRequest(card.FilePath, priority, out var request)) return;
        _ = ScheduleThumbnailRequest(request, token => GenerateThumbnailAsync(
            card, request, token, generateAsync, logger, logPrefix, onGenerated));
    }

    /// <summary>
    /// The whole thumbnail cache changed under the cards. Safe from any thread: every
    /// card drops its path on the UI thread, so the next request makes it again
    /// instead of the tile staying blank on a deleted file.
    /// </summary>
    protected void OnThumbnailCacheInvalidated() =>
        _dispatcherQueue.TryEnqueue(() => ResetThumbnailPaths(null));

    /// <summary>
    /// One cache file is missing or failed to decode. Safe from any thread; bursts
    /// (a cleared cache failing tile after tile) are folded into one pass.
    /// </summary>
    protected void OnThumbnailFileFailed(string cachePath)
    {
        _brokenThumbnailFiles.Enqueue(cachePath);
        if (Interlocked.Exchange(ref _brokenThumbnailFlushQueued, 1) != 0)
            return;
        if (!_dispatcherQueue.TryEnqueue(FlushBrokenThumbnailFiles))
            Volatile.Write(ref _brokenThumbnailFlushQueued, 0);
    }

    private void FlushBrokenThumbnailFiles()
    {
        Volatile.Write(ref _brokenThumbnailFlushQueued, 0);
        HashSet<string>? broken = null;
        while (_brokenThumbnailFiles.TryDequeue(out var path))
            (broken ??= new(StringComparer.OrdinalIgnoreCase)).Add(path);
        if (broken is not null)
            ResetThumbnailPaths(broken);
    }

    /// <summary>
    /// Drops thumbnail paths from the cards and the path cache: those in
    /// <paramref name="cachePaths"/>, or all of them when it is null. Call on the UI thread.
    /// </summary>
    internal void ResetThumbnailPaths(IReadOnlySet<string>? cachePaths)
    {
        var reset = 0;
        foreach (var item in _cardsSource)
        {
            if (item is not CardBase { ThumbnailPath: { } path } card) continue;
            if (cachePaths is not null && !cachePaths.Contains(path)) continue;
            card.ThumbnailPath = null;
            reset++;
        }

        if (cachePaths is null)
        {
            _thumbnailPathCache.Clear();
        }
        else
        {
            List<string>? stale = null;
            foreach (var (filePath, path) in _thumbnailPathCache)
            {
                if (cachePaths.Contains(path))
                    (stale ??= []).Add(filePath);
            }
            if (stale is not null)
            {
                foreach (var filePath in stale)
                    _thumbnailPathCache.Remove(filePath);
            }
        }

        // A file that was "not cached" may be there now (a moved cache folder).
        _thumbnailProbeMisses.Clear();
        if (reset > 0 || cachePaths is null)
            ThumbnailsInvalidated?.Invoke();
    }

    /// <summary>
    /// Looks for an existing disk-cache JPG off the UI thread, bounded by the
    /// cache-probe scheduler. Never opens the source card, so it is safe while the
    /// viewport is still scrolling. A recycled container cancels it through
    /// <see cref="ReleaseThumbnailRequest"/>.
    /// </summary>
    private void RequestCachedThumbnailProbe<TCard>(
        TCard card,
        Func<TCard, CancellationToken, Task<string?>> probeCachedAsync,
        IAppLogger logger,
        string logPrefix) where TCard : CardBase
    {
        if (_cacheProbeScheduler is not { } probeScheduler) return;
        var filePath = card.FilePath;
        if (_thumbnailProbeMisses.Contains(filePath)) return;
        if (_thumbnailRequests.TryGetValue(filePath, out var generating)
            && !generating.TokenSource.IsCancellationRequested)
        {
            return;
        }

        var sessionToken = _thumbnailCts?.Token ?? CancellationToken.None;
        if (sessionToken.IsCancellationRequested) return;
        if (_thumbnailProbes.TryGetValue(filePath, out var current))
        {
            if (!current.TokenSource.IsCancellationRequested) return;
            if (current.Handle is { } stale)
                probeScheduler.Cancel(stale);
            // Recycled and realized again before its completion arrived.
            RemoveThumbnailProbe(current);
        }

        var request = new ThumbnailRequest(
            filePath,
            ThumbnailWorkPriority.CachedOnly,
            _thumbnailSession,
            CancellationTokenSource.CreateLinkedTokenSource(sessionToken));
        _thumbnailProbes[filePath] = request;

        var handle = probeScheduler.Enqueue(
            ThumbnailWorkPriority.Visible,
            async token =>
            {
                string? path = null;
                try
                {
                    path = await probeCachedAsync(card, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) { logger.LogError($"{logPrefix}.ProbeThumbnail", ex, filePath); }

                var canceled = token.IsCancellationRequested;
                _dispatcherQueue.TryEnqueue(() => CompleteThumbnailProbe(request, card, path, canceled));
            },
            request.TokenSource.Token,
            () => _dispatcherQueue.TryEnqueue(() => CompleteThumbnailProbe(request, card, null, canceled: true)));
        if (handle is { } scheduled)
        {
            request.Handle = scheduled;
            return;
        }

        RemoveThumbnailProbe(request);
    }

    private void CompleteThumbnailProbe(ThumbnailRequest request, CardBase card, string? path, bool canceled)
    {
        if (!RemoveThumbnailProbe(request)) return;
        if (request.Session != _thumbnailSession) return;

        if (path is not null)
        {
            _thumbnailProbeMisses.Remove(card.FilePath);
            _thumbnailPathCache[card.FilePath] = path;
            if (!card.HasThumbnail)
                card.ThumbnailPath = path;
        }
        else if (!canceled)
        {
            _thumbnailProbeMisses.Add(card.FilePath);
        }
    }

    // Owns disposal of the probe's token source: only the call that finds the
    // request still tracked releases it, so a late completion is a no-op.
    private bool RemoveThumbnailProbe(ThumbnailRequest request)
    {
        if (!_thumbnailProbes.TryGetValue(request.FilePath, out var current)
            || !ReferenceEquals(current, request))
        {
            return false;
        }

        _thumbnailProbes.Remove(request.FilePath);
        request.TokenSource.Dispose();
        return true;
    }

    private async Task GenerateThumbnailAsync<TCard>(
        TCard card,
        ThumbnailRequest request,
        CancellationToken cancellationToken,
        Func<TCard, CancellationToken, Task<string?>> generateAsync,
        IAppLogger logger,
        string logPrefix,
        Action<TCard, string>? onGenerated) where TCard : CardBase
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (card.HasThumbnail) return;
            var thumbnailPath = await generateAsync(card, cancellationToken)
                .ConfigureAwait(false);
            if (thumbnailPath != null && !cancellationToken.IsCancellationRequested)
            {
                onGenerated?.Invoke(card, thumbnailPath);
                _dispatcherQueue.TryEnqueue(() =>
                {
                    _thumbnailProbeMisses.Remove(card.FilePath);
                    _thumbnailPathCache[card.FilePath] = thumbnailPath;
                    card.ThumbnailPath = thumbnailPath;
                });
            }
        }
        catch (OperationCanceledException ex) { logger.LogError($"{logPrefix}.GenerateThumbnailCanceled", ex, card.FilePath); }
        catch (Exception ex) { logger.LogError($"{logPrefix}.GenerateThumbnail", ex, card.FilePath); }
        finally
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                CompleteThumbnailRequest(request);
            });
        }
    }

    protected void ResetThumbnailState()
    {
        StartThumbnailSession();
        _thumbnailPathCache.Clear();
        _thumbnailProbeMisses.Clear();
        PendingThumbnailCount = 0;
    }

    // Retires the current session before a new one begins: the old source is
    // cancelled and disposed only after the requests it owns have been taken
    // off the scheduler, and the session number moves so late completions from
    // the retired session are ignored. The path cache is deliberately not
    // cleared here; only a full reload discards it.
    private void StartThumbnailSession()
    {
        var previousCts = _thumbnailCts;
        previousCts?.Cancel();
        CancelPendingThumbnailRequests();
        previousCts?.Dispose();
        _thumbnailCts = new CancellationTokenSource();
        _thumbnailSession++;
    }

    /// <summary>
    /// Starts a thumbnail request that belongs to the currently realized item.  A
    /// recycled container cancels this request, so off-screen work cannot occupy the
    /// decode gate ahead of thumbnails the user can actually see.
    /// </summary>
    protected bool TryBeginThumbnailRequest(
        string filePath,
        ThumbnailWorkPriority priority,
        out ThumbnailRequest request)
    {
        var sessionToken = _thumbnailCts?.Token ?? CancellationToken.None;
        if (sessionToken.IsCancellationRequested)
        {
            request = null!;
            return false;
        }

        if (_thumbnailRequests.TryGetValue(filePath, out var current))
        {
            // A visible request supersedes queued prefetch work. A matching or lower
            // priority request is already enough, unless it has been cancelled while
            // the container was recycled and then immediately realized again.
            if (!current.TokenSource.IsCancellationRequested
                && (current.Priority == ThumbnailWorkPriority.Visible
                    || priority == ThumbnailWorkPriority.Prefetch))
            {
                request = null!;
                return false;
            }

            current.TokenSource.Cancel();
            if (current.Handle is { } handle)
                _thumbnailScheduler.Cancel(handle);
        }

        request = new ThumbnailRequest(
            filePath,
            priority,
            _thumbnailSession,
            CancellationTokenSource.CreateLinkedTokenSource(sessionToken));
        _thumbnailRequests[filePath] = request;
        return true;
    }

    protected bool ScheduleThumbnailRequest(
        ThumbnailRequest request,
        Func<CancellationToken, Task> action)
    {
        PendingThumbnailCount++;
        var handle = _thumbnailScheduler.Enqueue(
            request.Priority,
            action,
            request.TokenSource.Token,
            () => _dispatcherQueue.TryEnqueue(() => CompleteThumbnailRequest(request)),
            sortKey: request.FilePath);
        if (handle is { } scheduled)
        {
            request.Handle = scheduled;
            return true;
        }

        PendingThumbnailCount = Math.Max(0, PendingThumbnailCount - 1);
        if (_thumbnailRequests.TryGetValue(request.FilePath, out var current)
            && ReferenceEquals(current, request))
        {
            _thumbnailRequests.Remove(request.FilePath);
        }
        request.TokenSource.Dispose();
        return false;
    }

    protected void ReleaseThumbnailRequest(string filePath)
    {
        if (_thumbnailProbes.TryGetValue(filePath, out var probe))
        {
            probe.TokenSource.Cancel();
            if (probe.Handle is { } probeHandle)
                _cacheProbeScheduler?.Cancel(probeHandle);
        }

        if (!_thumbnailRequests.TryGetValue(filePath, out var request)) return;
        request.TokenSource.Cancel();
        if (request.Handle is { } handle)
            _thumbnailScheduler.Cancel(handle);
    }

    /// <summary>
    /// Cancels thumbnail requests still waiting in the scheduler queue before disk
    /// decoding starts (e.g., on a large scrollbar jump), leaving active decodes to finish cleanly.
    /// </summary>
    public int CancelQueuedThumbnailRequests()
    {
        if (_thumbnailRequests.Count == 0) return 0;

        List<ThumbnailRequest>? removed = null;
        foreach (var request in _thumbnailRequests.Values)
        {
            if (request.Handle is not { } handle) continue;
            if (!_thumbnailScheduler.Cancel(handle)) continue;

            request.TokenSource.Cancel();
            (removed ??= []).Add(request);
        }

        if (removed is null) return 0;

        foreach (var request in removed)
        {
            if (_thumbnailRequests.TryGetValue(request.FilePath, out var current)
                && ReferenceEquals(current, request))
            {
                _thumbnailRequests.Remove(request.FilePath);
            }
        }

        return removed.Count;
    }

    public IDisposable PauseThumbnailPrefetch() => _thumbnailScheduler.PausePrefetch();

    protected void CompleteThumbnailRequest(ThumbnailRequest request)
    {
        request.TokenSource.Dispose();
        if (request.Session == _thumbnailSession)
            PendingThumbnailCount = Math.Max(0, PendingThumbnailCount - 1);

        if (_thumbnailRequests.TryGetValue(request.FilePath, out var current)
            && ReferenceEquals(current, request))
        {
            _thumbnailRequests.Remove(request.FilePath);
        }
    }

    protected CancellationToken BeginLoad()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        return _loadCts.Token;
    }

    private IBackgroundActivityCenter? _activityCenter;
    private string? _activityScanId;
    private Func<string>? _activityScanTitle;

    internal void ConfigureScanActivity(IBackgroundActivityCenter center, string id, Func<string> title)
    {
        _activityCenter = center;
        _activityScanId = id;
        _activityScanTitle = title;
    }

    protected async Task RunLoadAsync(Func<CancellationToken, Task> load,
        IAppLogger logger, string cancellationOperation, Action? cancelMetadata = null)
    {
        var cancellationToken = BeginLoad();
        var loadSource = _loadCts;
        // Asynchronous, so a waiter sees IsLoading already cleared below.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _currentLoad = completion.Task;
        cancelMetadata?.Invoke();
        ResetThumbnailState();

        IsLoading = true;
        using var activity = _activityCenter is not null && _activityScanId is not null && _activityScanTitle is not null
            ? _activityCenter.Begin(_activityScanId, _activityScanTitle())
            : null;
        try
        {
            await load(cancellationToken);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogError(cancellationOperation, ex);
        }
        finally
        {
            // Dispose can run while load is awaiting; reading a disposed CTS.Token throws.
            if (ReferenceEquals(_loadCts, loadSource))
                IsLoading = false;
            RaiseCardsReloaded();
            completion.TrySetResult();
        }
    }

    private Task<bool>? _fileCountCheck;
    // Completes when the latest RunLoadAsync ends, whether or not it finished.
    private Task? _currentLoad;

    /// <summary>
    /// Rescans the folders when the number of card files on disk no longer
    /// matches what this gallery holds, and reports whether it did.
    /// </summary>
    /// <remarks>
    /// Leaving a page cancels a load that is still scanning, which leaves the
    /// gallery with only the cards it had reached (or, for scenes, the cached
    /// ones). The watcher can also miss files when a large import overflows
    /// its buffer. Either way the gallery is short of what is on disk, and
    /// nothing else would notice, because a gallery that holds any card counts
    /// as loaded. Counting files is cheap next to a rescan, which opens every
    /// one of them, so only a mismatch pays for that.
    /// </remarks>
    public Task<bool> ReloadIfFileCountChangedAsync()
    {
        if (_fileCountCheck is { IsCompleted: false } running)
            return running;
        // Never loaded: whoever shows the gallery starts its first load.
        if (!IsLoading && _cardsSource.Count == 0)
            return Task.FromResult(false);
        return _fileCountCheck = CheckFileCountAsync();
    }

    private async Task<bool> CheckFileCountAsync()
    {
        // A load in progress changes the cards anyway, and may itself be
        // cancelled before it finishes, so count only once it has ended.
        var waitedForLoad = false;
        if (IsLoading && _currentLoad is { } load)
        {
            await load;
            waitedForLoad = true;
        }

        if (_cardsSource.Count == 0)
            return waitedForLoad;
        var onDisk = await CountCardFilesOnDiskAsync();
        // A load that started meanwhile brings the gallery up to date itself.
        if (onDisk is not { } count || IsLoading)
            return waitedForLoad;
        if (count == _cardsSource.Count + UnreadableCardFileCount)
            return waitedForLoad;

        await ReloadCardsAsync();
        return true;
    }

    /// <summary>The number of card files in this gallery's folders, or null when unknown.</summary>
    protected virtual Task<int?> CountCardFilesOnDiskAsync() => Task.FromResult<int?>(null);

    /// <summary>Files the last scan found but could not read as cards.</summary>
    protected virtual int UnreadableCardFileCount => 0;

    protected virtual Task ReloadCardsAsync() => Task.CompletedTask;

    /// <summary>
    /// Holds view notifications while an initial folder scan is adding batches.
    /// Without this deferral, every partial, re-sorted batch can recycle the same
    /// visible GridView containers, making their thumbnail and author bindings
    /// visibly flash until the scan completes.
    /// </summary>
    protected IDisposable DeferCardsViewRefresh() => CardsView.DeferRefresh();

    protected IDisposable BeginBulkCardMutation()
        => new CompositeScope(_isEmptyNotifications.Defer(), DeferExternalNotifications?.Invoke());

    protected Task YieldToUiAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        if (cancellationToken.CanBeCanceled)
            registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

        if (!_dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                registration.Dispose();
                tcs.TrySetResult();
            }))
        {
            registration.Dispose();
            tcs.TrySetResult();
        }

        return tcs.Task;
    }

    private sealed class CompositeScope(IDisposable first, IDisposable? second) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            second?.Dispose();
            first.Dispose();
        }
    }

    /// <summary>
    /// Creates a card instance from its cache entry, clearing <see cref="CardBase.ThumbnailPath"/>
    /// when the thumbnail is missing from disk so it regenerates lazily.
    /// </summary>
    protected static TCard CreateCardFromCache<TCard>(
        CachedCardEntry entry,
        HashSet<string> staleThumbnails,
        Func<CachedCardEntry, TCard> createCard) where TCard : CardBase
    {
        var card = createCard(entry);
        if (entry.ThumbnailPath is not null && !staleThumbnails.Contains(entry.FilePath))
            card.ThumbnailPath = entry.ThumbnailPath;
        return card;
    }

    /// <summary>
    /// Validates cached thumbnails, materializes cards off the UI thread, and publishes them
    /// in a first-screenful batch followed by UI-chunked slices.
    /// </summary>
    private protected async Task PopulateCachedCardsAsync<TCard>(
        Dictionary<string, CachedCardEntry> relevantCached,
        Dictionary<string, TCard> cardIndex,
        Func<CachedCardEntry, HashSet<string>, TCard> createCard,
        List<StartupPhase>? timing,
        string timingLibrary,
        Func<long> lap,
        CancellationToken cancellationToken,
        Action<TCard>? onAdded = null,
        Action? afterFirstScreen = null,
        Func<Task>? waitBeforeFirstScreen = null) where TCard : CardBase
    {
        var presence = await Task.Run(() => ThumbnailPresence.Find(
            relevantCached.Select(kv => (kv.Key, kv.Value.ThumbnailPath))), cancellationToken);
        var staleThumbnails = new HashSet<string>(presence.Missing, StringComparer.OrdinalIgnoreCase);
        timing?.Add(new(timingLibrary, "thumbs.check", lap(), [("folders", presence.FoldersListed), ("missing", presence.Missing.Count)]));

        var made = await Task.Run(() => relevantCached
            .Select(kv => (kv.Key, Card: createCard(kv.Value, staleThumbnails)))
            .ToArray(), cancellationToken);
        if (waitBeforeFirstScreen is not null)
            await waitBeforeFirstScreen();

        void AddRange((string Key, TCard Card)[] items, int start, int count)
        {
            var end = start + count;
            for (var i = start; i < end; i++)
            {
                var (filePath, card) = items[i];
                if (card.ThumbnailPath is not null)
                    _thumbnailPathCache[filePath] = card.ThumbnailPath;
                if (cardIndex.TryAdd(card.FilePath, card))
                {
                    _cardsSource.Add(card);
                    onAdded?.Invoke(card);
                }
            }
        }

        var firstCount = Math.Min(AppLimits.FirstScreenCards, made.Length);
        using (BeginBulkCardMutation())
        using (CardsView.DeferRefresh())
            AddRange(made, 0, firstCount);
        ApplyFilter();
        await YieldToUiAsync(cancellationToken);
        afterFirstScreen?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();

        if (made.Length > firstCount)
        {
            using (BeginBulkCardMutation())
            using (CardsView.DeferRefresh())
            {
                for (var offset = firstCount; offset < made.Length; offset += AppLimits.BulkCardUiChunkSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = Math.Min(AppLimits.BulkCardUiChunkSize, made.Length - offset);
                    AddRange(made, offset, count);
                    if (offset + count < made.Length)
                        await YieldToUiAsync(cancellationToken);
                }
            }
            ApplyFilter();
        }

        RaiseViewRefreshed();
        timing?.Add(new(timingLibrary, "cache.shown", lap(), [("cards", _cardsSource.Count)]));
    }

    // For galleries whose scan result needs only path de-duplication before adding.
    // The supplied index uses the caller's existing comparer and belongs to this source.
    protected void PublishScannedCards<TCard>(IEnumerable<TCard> batch,
        Dictionary<string, TCard> index, CancellationToken token) where TCard : CardBase
    {
        token.ThrowIfCancellationRequested();
        PublishScannedBatch(() =>
        {
            foreach (var card in batch)
            {
                if (!index.TryAdd(card.FilePath, card)) continue;
                _cardsSource.Add(card);
            }
        }, token);
    }

    // ScanFoldersAsync invokes this synchronous producer callback on its worker.
    protected void PublishScannedBatch(Action applyBatch, CancellationToken token)
        => AwaitedUiPublication.InvokeBlocking(
            action => _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => action()),
            () =>
            {
                using (BeginBulkCardMutation())
                using (CardsView.DeferRefresh())
                    applyBatch();
            },
            // 30 s, not 10: at start the UI thread is busy putting the scene
            // cache on screen, and a character or outfit batch that gave up
            // abandoned that whole load (crash.log, AuthorSource.InitialLoad),
            // which then started over only when its tab was opened.
            AppTiming.ScanBatchUiWait, token);

    public virtual void Activate()
    {
        ActivateThumbnailRequests();
    }

    public void ActivateThumbnailRequests()
    {
        if (_thumbnailCts is not null && !_thumbnailCts.IsCancellationRequested)
            return;

        StartThumbnailSession();
        PendingThumbnailCount = 0;
    }

    // Derived Dispose methods retain their own metadata and event cleanup after this.
    protected void DisposeWorkCancellationSources()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
    }

    public virtual void CancelPendingWork()
    {
        _loadCts?.Cancel();
        _thumbnailCts?.Cancel();
        CancelPendingThumbnailRequests();
    }

    protected void OnShowFileNamesSettingChanged(bool value)
    {
        _dispatcherQueue.TryEnqueue(() => ShowFileNames = value);
    }

    protected void RefreshFilterAndNotify()
    {
        CardsView.RefreshFilter();
        OnPropertyChanged(nameof(IsEmpty));
        RaiseViewRefreshed();
    }

    protected void RaiseCardsReloaded() => CardsReloaded?.Invoke();
    protected void RaiseViewRefreshed() => ViewRefreshed?.Invoke();

    private void CancelPendingThumbnailRequests()
    {
        foreach (var request in _thumbnailRequests.Values)
        {
            request.TokenSource.Cancel();
            if (request.Handle is { } handle)
                _thumbnailScheduler.Cancel(handle);
        }
        _thumbnailRequests.Clear();

        foreach (var probe in _thumbnailProbes.Values)
        {
            probe.TokenSource.Cancel();
            if (probe.Handle is { } handle)
                _cacheProbeScheduler?.Cancel(handle);
        }
        // Late completions find nothing tracked and do nothing, so the sources
        // are released here.
        foreach (var probe in _thumbnailProbes.Values)
            probe.TokenSource.Dispose();
        _thumbnailProbes.Clear();
    }

    protected sealed class ThumbnailRequest(
        string filePath,
        ThumbnailWorkPriority priority,
        long session,
        CancellationTokenSource tokenSource)
    {
        public string FilePath { get; } = filePath;
        public ThumbnailWorkPriority Priority { get; } = priority;
        public long Session { get; } = session;
        public CancellationTokenSource TokenSource { get; } = tokenSource;
        public ThumbnailWorkHandle? Handle { get; set; }
    }
}

/// <summary>Library-wide author or tag filter applied on top of the active gallery's base filters.</summary>
public sealed record LibraryFacetFilter(
    LibraryFacetKind Kind,
    string Key,
    string Label,
    AuthorKey? AuthorKey = null,
    IReadOnlySet<string>? CardPaths = null)
{
    public bool Matches(CardBase card) => Kind switch
    {
        LibraryFacetKind.Author => AuthorKey is { } key && (card as IAuthorOwner)?.Author?.Key == key,
        LibraryFacetKind.Tag => CardPaths is not null && CardPaths.Contains(card.FilePath),
        _ => false,
    };
}
