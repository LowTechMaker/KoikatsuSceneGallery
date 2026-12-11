namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Coalesces rapid persistence requests onto a background timer and supports
/// immediate, single-flight flushing during explicit saves or app shutdown.
/// </summary>
internal sealed class AsyncDebouncedSaver : IDisposable
{
    private readonly Func<CancellationToken, Task> _persistAsync;
    private readonly TimeSpan _debounceDelay;
    private readonly Action<Exception>? _onError;
    private readonly Lock _gate = new();
    private readonly Timer _timer;
    private bool _dirty;
    private bool _flushRequested;
    private bool _disposed;
    private Task? _activeFlush;

    public AsyncDebouncedSaver(
        Func<CancellationToken, Task> persistAsync,
        TimeSpan debounceDelay,
        Action<Exception>? onError = null)
    {
        _persistAsync = persistAsync ?? throw new ArgumentNullException(nameof(persistAsync));
        _debounceDelay = debounceDelay;
        _onError = onError;
        _timer = new Timer(OnTimerElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Schedule()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _dirty = true;
            if (_activeFlush is null)
                _timer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public Task FlushNowAsync()
    {
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            _dirty = true;
        }
        return FlushAsync();
    }

    public async Task FlushAsync()
    {
        while (true)
        {
            Task? task;
            lock (_gate)
            {
                if (!_dirty && _activeFlush is null) return;
                _flushRequested = true;
                if (!_disposed)
                    _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (_activeFlush is null && _dirty)
                    _activeFlush = Task.Run(RunLoopAsync);
                task = _activeFlush;
            }

            if (task is not null)
                await task.ConfigureAwait(false);
            else
                return;
        }
    }

    private void OnTimerElapsed(object? _)
    {
        lock (_gate)
        {
            if (_disposed || !_dirty || _activeFlush is not null) return;
            _activeFlush = Task.Run(RunLoopAsync);
        }
    }

    private async Task RunLoopAsync()
    {
        while (true)
        {
            lock (_gate)
            {
                if (!_dirty)
                {
                    _activeFlush = null;
                    _flushRequested = false;
                    return;
                }
                _dirty = false;
            }

            try
            {
                await _persistAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onError?.Invoke(ex);
            }

            lock (_gate)
            {
                if (!_dirty)
                {
                    _activeFlush = null;
                    _flushRequested = false;
                    return;
                }

                if (!_flushRequested && !_disposed)
                {
                    _activeFlush = null;
                    _timer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        _timer.Dispose();
    }
}
