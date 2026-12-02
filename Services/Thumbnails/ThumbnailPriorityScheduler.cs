using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Services;

public enum ThumbnailWorkPriority
{
    Prefetch,
    Visible,
    /// <summary>
    /// A request, not a scheduler lane: resolve the thumbnail only from an existing
    /// disk-cache JPG and never open the source card. Galleries run these on their
    /// own bounded probe scheduler so they stay available while the user scrolls.
    /// </summary>
    CachedOnly
}

/// <summary>
/// Runs a bounded number of thumbnail jobs. Visible work is consumed before
/// prefetch work, and the newest work within either class is consumed first.
/// </summary>
public sealed class ThumbnailPriorityScheduler : IDisposable
{
    private const int DefaultCapacity = AppLimits.ThumbnailQueue;
    private const int DefaultWorkerCount = AppLimits.ThumbnailWorkers;

    // These short queue-only critical sections are also entered during WinUI
    // container realization. Monitor waits on an STA pump COM/window messages,
    // which can reenter a protected XAML layout tick and fail fast (0xc000027b).
    // A SpinLock does not pump messages. Keep all work, callbacks and semaphore
    // operations outside it; do not make this mutable struct readonly.
    private SpinLock _sync = new(enableThreadOwnerTracking: false);
    private readonly LinkedList<WorkItem> _visible = [];
    private readonly LinkedList<WorkItem> _prefetch = [];
    private readonly Dictionary<long, LinkedListNode<WorkItem>> _pending = [];
    private readonly SemaphoreSlim _available = new(0);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly int _capacity;
    private int _keyedVisibleCount;
    private int _keyedPrefetchCount;
    private int _prefetchPauseCount;
    private int _pendingSignals;
    private long _nextId;
    private bool _disposed;

    public bool IsPrefetchPaused => Volatile.Read(ref _prefetchPauseCount) > 0;

    public ThumbnailPriorityScheduler(
        int capacity = DefaultCapacity,
        int workerCount = DefaultWorkerCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(workerCount, 1);

        _capacity = capacity;
        for (var index = 0; index < workerCount; index++)
            _ = Task.Run(ConsumeAsync);
    }

    /// <summary>
    /// Enqueues work without blocking the caller. Prefetch work is rejected when
    /// the queue is full; visible work evicts the oldest prefetch first.
    /// When <paramref name="sortKey"/> is provided, queued items in the same priority
    /// lane are dispatched in ascending ordinal path order to reduce HDD seek overhead.
    /// </summary>
    public ThumbnailWorkHandle? Enqueue(
        ThumbnailWorkPriority priority,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken,
        Action? onDiscarded = null,
        string? sortKey = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (cancellationToken.IsCancellationRequested) return null;

        WorkItem? discarded = null;
        var signalsToRelease = 0;
        ThumbnailWorkHandle? handle;
        var lockTaken = false;
        try
        {
            _sync.Enter(ref lockTaken);
            if (_disposed) return null;

            if (_pending.Count >= _capacity)
            {
                if (priority == ThumbnailWorkPriority.Prefetch)
                    return null;

                discarded = _prefetch.First is not null
                    ? EvictOldestLocked(_prefetch, ref _keyedPrefetchCount)
                    : EvictOldestLocked(_visible, ref _keyedVisibleCount);
            }

            handle = new ThumbnailWorkHandle(++_nextId);
            var item = new WorkItem(handle.Value, action, cancellationToken, onDiscarded, sortKey);
            var node = priority == ThumbnailWorkPriority.Visible
                ? _visible.AddFirst(item)
                : _prefetch.AddFirst(item);
            if (sortKey is not null)
            {
                if (priority == ThumbnailWorkPriority.Visible) _keyedVisibleCount++;
                else _keyedPrefetchCount++;
            }
            _pending.Add(handle.Value.Id, node);
            signalsToRelease = ComputeSignalsToReleaseLocked();
        }
        finally
        {
            if (lockTaken) _sync.Exit();
        }

        if (signalsToRelease > 0)
            _available.Release(signalsToRelease);
        InvokeDiscarded(discarded);
        return handle;
    }

    /// <summary>
    /// Pauses consumption of background prefetch work while keeping visible work
    /// running. Nested pauses stack until all returned leases are disposed.
    /// </summary>
    public IDisposable PausePrefetch()
    {
        var lockTaken = false;
        try
        {
            _sync.Enter(ref lockTaken);
            _prefetchPauseCount++;
        }
        finally
        {
            if (lockTaken) _sync.Exit();
        }

        return new PrefetchPauseLease(this);
    }

    private void ResumePrefetch()
    {
        var signalsToRelease = 0;
        var lockTaken = false;
        try
        {
            _sync.Enter(ref lockTaken);
            if (_prefetchPauseCount > 0)
                _prefetchPauseCount--;
            if (!_disposed && _prefetchPauseCount == 0)
                signalsToRelease = ComputeSignalsToReleaseLocked();
        }
        finally
        {
            if (lockTaken) _sync.Exit();
        }

        if (signalsToRelease > 0)
            _available.Release(signalsToRelease);
    }

    /// <summary>
    /// Removes pending work in O(1) and returns true if it was still queued.
    /// Running work is cancelled by its caller's token.
    /// </summary>
    public bool Cancel(ThumbnailWorkHandle handle)
    {
        WorkItem? discarded = null;
        var lockTaken = false;
        try
        {
            _sync.Enter(ref lockTaken);
            if (_pending.Remove(handle.Id, out var node))
            {
                var list = node.List!;
                list.Remove(node);
                if (node.Value.SortKey is not null)
                {
                    if (ReferenceEquals(list, _visible))
                        _keyedVisibleCount = Math.Max(0, _keyedVisibleCount - 1);
                    else
                        _keyedPrefetchCount = Math.Max(0, _keyedPrefetchCount - 1);
                }
                discarded = node.Value;
            }
        }
        finally
        {
            if (lockTaken) _sync.Exit();
        }

        InvokeDiscarded(discarded);
        return discarded is not null;
    }

    private int ComputeSignalsToReleaseLocked()
    {
        if (_disposed) return 0;
        var runnable = _visible.Count + (_prefetchPauseCount == 0 ? _prefetch.Count : 0);
        var needed = runnable - _pendingSignals;
        if (needed <= 0) return 0;
        _pendingSignals += needed;
        return needed;
    }

    private WorkItem? EvictOldestLocked(LinkedList<WorkItem> queue, ref int keyedCount)
    {
        var node = queue.Last;
        if (node is null) return null;

        queue.RemoveLast();
        _pending.Remove(node.Value.Handle.Id);
        if (node.Value.SortKey is not null)
            keyedCount = Math.Max(0, keyedCount - 1);
        return node.Value;
    }

    private async Task ConsumeAsync()
    {
        try
        {
            while (true)
            {
                await _available.WaitAsync(_shutdown.Token).ConfigureAwait(false);

                WorkItem? item;
                var lockTaken = false;
                try
                {
                    _sync.Enter(ref lockTaken);
                    _pendingSignals = Math.Max(0, _pendingSignals - 1);
                    item = TakeNextLocked();
                }
                finally
                {
                    if (lockTaken) _sync.Exit();
                }

                if (item is null)
                    continue;

                if (item.CancellationToken.IsCancellationRequested)
                {
                    InvokeDiscarded(item);
                    continue;
                }

                try
                {
                    await item.Action(item.CancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (item.CancellationToken.IsCancellationRequested)
                {
                    // Expected when the card leaves the realized range.
                }
                catch
                {
                    // Individual jobs log their failures. Keep the worker alive.
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            // Scheduler disposal ends worker loops.
        }
    }

    private static void InvokeDiscarded(WorkItem? item)
    {
        if (item?.OnDiscarded is not { } callback) return;
        try
        {
            callback();
        }
        catch
        {
            // Cleanup notifications must never stop a scheduler worker.
        }
    }

    private WorkItem? TakeNextLocked()
    {
        if (_visible.First is not null)
            return TakeFromQueueLocked(_visible, ref _keyedVisibleCount);

        if (_prefetchPauseCount == 0 && _prefetch.First is not null)
            return TakeFromQueueLocked(_prefetch, ref _keyedPrefetchCount);

        return null;
    }

    private WorkItem? TakeFromQueueLocked(LinkedList<WorkItem> queue, ref int keyedCount)
    {
        var node = queue.First;
        if (node is null) return null;

        if (keyedCount > 0)
        {
            var best = node;
            for (var cur = node.Next; cur is not null; cur = cur.Next)
            {
                if (cur.Value.SortKey is null)
                    continue;
                if (best.Value.SortKey is null
                    || StringComparer.OrdinalIgnoreCase.Compare(cur.Value.SortKey, best.Value.SortKey) < 0)
                {
                    best = cur;
                }
            }
            node = best;
        }

        queue.Remove(node);
        _pending.Remove(node.Value.Handle.Id);
        if (node.Value.SortKey is not null)
            keyedCount = Math.Max(0, keyedCount - 1);
        return node.Value;
    }

    public void Dispose()
    {
        var lockTaken = false;
        try
        {
            _sync.Enter(ref lockTaken);
            if (_disposed) return;
            _disposed = true;
            _visible.Clear();
            _prefetch.Clear();
            _pending.Clear();
            _keyedVisibleCount = 0;
            _keyedPrefetchCount = 0;
            _pendingSignals = 0;
        }
        finally
        {
            if (lockTaken) _sync.Exit();
        }

        _shutdown.Cancel();
        // Workers may still be returning from WaitAsync. Leave these primitives alive
        // until process shutdown instead of racing them with Dispose on the UI thread.
    }

    private sealed class PrefetchPauseLease(ThumbnailPriorityScheduler owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.ResumePrefetch();
        }
    }

    private sealed record WorkItem(
        ThumbnailWorkHandle Handle,
        Func<CancellationToken, Task> Action,
        CancellationToken CancellationToken,
        Action? OnDiscarded,
        string? SortKey);
}

public readonly record struct ThumbnailWorkHandle(long Id);
