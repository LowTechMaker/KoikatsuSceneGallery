namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Tracks asynchronous operations across an owner's shutdown boundary.
/// <see cref="StopAsync"/> synchronously rejects new work before returning
/// a task that completes once all accepted leases have been disposed.
/// </summary>
internal sealed class AsyncOperationDrain
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _active;
    private bool _stopping;

    internal bool IsStopping
    {
        get { lock (_gate) return _stopping; }
    }

    internal IDisposable? TryEnter()
    {
        lock (_gate)
        {
            if (_stopping) return null;
            _active++;
            return new Lease(this);
        }
    }

    private void Release()
    {
        lock (_gate)
        {
            _active--;
            if (_stopping && _active == 0) _drained.TrySetResult();
        }
    }

    internal Task StopAsync()
    {
        lock (_gate)
        {
            _stopping = true;
            if (_active == 0) _drained.TrySetResult();
            return _drained.Task;
        }
    }

    private sealed class Lease(AsyncOperationDrain owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.Release();
        }
    }
}
