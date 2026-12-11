using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The app's one way to read and change <see cref="CardStateStore"/>: it knows
/// the library roots and keeps hashing off the UI thread, so pages only say
/// which card and which flag.
/// </summary>
internal sealed class CardStateService : IDisposable
{
    private static readonly TimeSpan DefaultMarkUsedDebounce = TimeSpan.FromMilliseconds(250);

    private readonly CardStateStore _store;
    private readonly Func<string[]> _getRoots;
    private readonly IAppLogger _logger;
    private readonly Func<string, CancellationToken, string?> _computeHash;
    // One for the app's lifetime: it remembers what it hashed, so a reconcile
    // after every library reload only reads cards it has not seen before.
    private readonly CardStateReconciler _reconciler;
    // Reloads can come in quick succession; overlapping runs would hash the
    // same cards twice before either remembered them.
    private readonly SemaphoreSlim _reconcileGate = new(1, 1);
    private readonly AsyncOperationDrain _operations = new();
    private readonly Lock _pendingUsedLock = new();
    private readonly List<(string Path, DateTimeOffset? At)> _pendingUsed = [];
    private readonly AsyncDebouncedSaver _usedSaver;
    /// <summary>
    /// Cancelled when the app stops: a reconcile can hash every card in the library
    /// (a state whose card was deleted is never found), and closing used to wait for
    /// all of it (user report: the app took ~5 s to close; the shutdown log named this
    /// service).
    /// </summary>
    private readonly CancellationTokenSource _stopCts = new();
    private string[] _pendingRoots = [];
    private int _stopping;
    private int _disposed;

    public CardStateService(CardStateStore store, SettingsViewModel settings, IAppLogger logger)
        : this(
            store,
            () => [.. settings.FolderPaths, .. settings.CharacterFolderPaths, .. settings.CoordinateFolderPaths],
            logger)
    {
    }

    internal CardStateService(
        CardStateStore store,
        Func<string[]> getRoots,
        IAppLogger logger,
        Func<string, CancellationToken, string?>? computeHash = null,
        TimeSpan? markUsedDebounce = null)
    {
        _store = store;
        _getRoots = getRoots;
        _logger = logger;
        _computeHash = computeHash ?? CardPayloadHash.TryCompute;
        _reconciler = new CardStateReconciler(store, _computeHash);
        _usedSaver = new AsyncDebouncedSaver(
            FlushPendingUsedAsync,
            markUsedDebounce ?? DefaultMarkUsedDebounce,
            ex => _logger.LogError("CardState.MarkUsed", ex));
    }

    /// <summary>Raised with the card's full path, on a background thread.</summary>
    public event Action<string>? StateChanged
    {
        add => _store.StateChanged += value;
        remove => _store.StateChanged -= value;
    }

    private string[] Roots() => _getRoots();

    /// <summary>Reads the state files off the UI thread. Cheap to call again.</summary>
    public Task EnsureLoadedAsync()
    {
        var roots = Roots();
        return Task.Run(() => _store.EnsureLoaded(roots));
    }

    /// <summary>The stored state of the card at this path; null when it has none or nothing is loaded yet.</summary>
    public CardState? Get(string filePath) => _store.TryGetByPath(filePath);

    public bool Has(string filePath, CardFlag flag) => Get(filePath)?.Has(flag) == true;

    public IReadOnlyList<(string FullPath, CardState State)> Snapshot() => _store.Snapshot();

    /// <summary>Sets <paramref name="flag"/> on every card; returns how many could not be saved.</summary>
    public async Task<int> SetAsync(IReadOnlyList<string> filePaths, CardFlag flag, bool value)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return filePaths.Count;

        var roots = Roots();
        var hashed = await Task.Run(() =>
        {
            _store.EnsureLoaded(roots);
            return filePaths.Select(path => (path, hash: _computeHash(path, CancellationToken.None))).ToArray();
        });

        var failed = 0;
        foreach (var (path, hash) in hashed)
        {
            if (hash is null || !await _store.SetFlagAsync(path, hash, flag, value))
                failed++;
        }
        return failed;
    }

    /// <summary>Flips <paramref name="flag"/> on one card; returns the new value, or null when it could not be saved.</summary>
    public async Task<bool?> ToggleAsync(string filePath, CardFlag flag)
    {
        var value = !Has(filePath, flag);
        return await SetAsync([filePath], flag, value) == 0 ? value : null;
    }

    /// <summary>The rating the card at this path was filed under, or null when none is recorded or nothing is loaded yet.</summary>
    public int? FiledRatingOf(string filePath) => Get(filePath)?.FiledRating;

    /// <summary>
    /// Records the rating the card was filed under, loading the state files
    /// first. False when it could not be stored. <paramref name="hash"/> is
    /// computed when not given.
    /// </summary>
    public async Task<bool> SetFiledRatingAsync(string filePath, string? hash, int? rating)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return false;

        var roots = Roots();
        return await Task.Run(async () =>
        {
            _store.EnsureLoaded(roots);
            return (hash ?? _computeHash(filePath, CancellationToken.None)) is { } known
                   && await _store.SetFiledRatingAsync(filePath, known, rating).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Records the filed rating of many cards, hashing them off the UI thread
    /// and writing each state file once. Returns how many could not be stored
    /// (not a card, outside every library root, or a read-only root).
    /// </summary>
    public async Task<int> SetFiledRatingsAsync(IReadOnlyList<(string FilePath, int Rating)> ratings)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return ratings.Count;

        var roots = Roots();
        return await Task.Run(async () =>
        {
            _store.EnsureLoaded(roots);
            var hashed = ratings
                .Select(r => (r.FilePath, Hash: _computeHash(r.FilePath, CancellationToken.None), r.Rating))
                .ToList();
            var notCards = hashed.Count(r => r.Hash is null);
            var failed = await _store.SetFiledRatingsAsync(
                [.. hashed.Where(r => r.Hash is not null).Select(r => (r.FilePath, r.Hash!, r.Rating))]).ConfigureAwait(false);
            return notCards + failed;
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Files the rating of every card an import just committed, when it is
    /// above G (<see cref="ImportFiledRatings"/>). New folders have no rating
    /// folder, so this is what keeps an imported R-18 card from reading as G.
    /// Failures are logged, and counted for the caller to tell the user: the
    /// import itself has succeeded, but those cards now read as G.
    /// </summary>
    /// <returns>How many ratings could not be recorded.</returns>
    public async Task<int> FileImportedRatingsAsync(IReadOnlyList<string> committedPaths, IEnumerable<Models.ImportItem> items)
    {
        var filed = ImportFiledRatings.ForCommitted(committedPaths,
            items.Select(item => (item.DestinationPath, (int)item.Rating)).ToList());
        if (filed.Count == 0) return 0;
        try
        {
            var failed = await SetFiledRatingsAsync(filed).ConfigureAwait(false);
            if (failed > 0)
                _logger.LogError("CardState.FileImportedRatings",
                    new IOException($"{failed} of {filed.Count} imported ratings could not be recorded."));
            return failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("CardState.FileImportedRatings", ex);
            return filed.Count;
        }
    }

    /// <summary>
    /// For the library migration: files each card's folder-implied rating at
    /// its current (old) path, unless it already has one at least as high, and
    /// returns the paths that could not be filed (not a card, or a store that
    /// would not take it). Those cards must not leave their rating folder.
    /// </summary>
    public async Task<IReadOnlyList<string>> RecordFolderRatingsAsync(IReadOnlyList<(string Path, int Rating)> ratings)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return [.. ratings.Select(r => r.Path)];

        var roots = Roots();
        return await Task.Run(async () =>
        {
            _store.EnsureLoaded(roots);
            var failed = new List<string>();
            var batch = new List<(string, string, int)>(ratings.Count);
            foreach (var (path, rating) in ratings)
            {
                if (_store.TryGetByPath(path)?.FiledRating is { } filed && filed >= rating) continue;
                if (_computeHash(path, CancellationToken.None) is { } hash) batch.Add((path, hash, rating));
                else failed.Add(path);
            }
            failed.AddRange(await _store.SetFiledRatingsReportingAsync(batch).ConfigureAwait(false));
            return (IReadOnlyList<string>)failed;
        }).ConfigureAwait(false);
    }

    /// <summary>Re-points the states of cards the app moved, by their old paths; one write per root.</summary>
    public async Task<int> MovePathsAsync(IReadOnlyList<(string From, string To)> moves)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return 0;

        var roots = Roots();
        return await Task.Run(async () =>
        {
            _store.EnsureLoaded(roots);
            return await _store.MovePathsAsync(moves).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// The app just moved this card (its hash is known): point its state at
    /// the new path now rather than waiting for the next reconcile.
    /// </summary>
    public async Task ResolveMovedAsync(string newPath, string hash)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return;

        var roots = Roots();
        await Task.Run(async () =>
        {
            _store.EnsureLoaded(roots);
            await _store.ResolveAsync(newPath, hash).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Re-attaches states whose card was moved or renamed outside the app to
    /// the card in <paramref name="livePaths"/> with the same hash, off the UI
    /// thread. Each re-attached card raises <see cref="StateChanged"/>.
    /// Returns how many were re-attached. Stopping the service ends it after the
    /// card in hand: what is left is done on the next run.
    /// </summary>
    public async Task<int> ReconcileAsync(IReadOnlyCollection<string> livePaths, CancellationToken cancellationToken = default)
    {
        using var lease = _operations.TryEnter();
        if (lease is null) return 0;

        var roots = Roots();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopCts.Token);
        var token = linked.Token;
        try
        {
            return await Task.Run(async () =>
            {
                await _reconcileGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    _store.EnsureLoaded(roots);
                    return await _reconciler.ReconcileAsync(livePaths, token).ConfigureAwait(false);
                }
                finally
                {
                    _reconcileGate.Release();
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Stopped, not cancelled by the caller: nothing more to report.
            return 0;
        }
    }

    /// <summary>
    /// Records the cards as used. Called from drag and copy handlers, which
    /// run on the UI thread and must not wait for disk: this returns at once
    /// and coalesces bursts onto a single background store write.
    /// </summary>
    public void MarkUsed(IReadOnlyList<string> filePaths, DateTimeOffset? at = null)
    {
        if (filePaths.Count == 0) return;

        var roots = Roots();
        lock (_pendingUsedLock)
        {
            if (Volatile.Read(ref _stopping) != 0) return;
            _pendingRoots = roots;
            foreach (var path in filePaths)
                _pendingUsed.Add((path, at));
        }

        _usedSaver.Schedule();
    }

    private async Task FlushPendingUsedAsync(CancellationToken _)
    {
        List<(string Path, DateTimeOffset? At)> batch;
        string[] roots;
        lock (_pendingUsedLock)
        {
            if (_pendingUsed.Count == 0) return;
            batch = [.. _pendingUsed];
            _pendingUsed.Clear();
            roots = _pendingRoots;
        }

        _store.EnsureLoaded(roots);
        var hashed = new List<(string FullPath, string Hash, DateTimeOffset? At)>(batch.Count);
        foreach (var (path, at) in batch)
        {
            if (_computeHash(path, CancellationToken.None) is { } hash)
                hashed.Add((path, hash, at));
        }

        if (hashed.Count > 0)
            await _store.MarkUsedBatchAsync(hashed).ConfigureAwait(false);
    }

    public Task StopAsync()
    {
        lock (_pendingUsedLock)
            Volatile.Write(ref _stopping, 1);

        // A running reconcile stops after the card in hand instead of hashing the rest
        // of the library while the app waits to close.
        try { _stopCts.Cancel(); }
        catch (ObjectDisposedException) { }

        var opsStop = _operations.StopAsync();
        var usedFlush = _usedSaver.FlushAsync();
        return Task.WhenAll(opsStop, usedFlush);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Volatile.Write(ref _stopping, 1);
        _usedSaver.Dispose();
        _reconcileGate.Dispose();
        _stopCts.Dispose();
    }
}
