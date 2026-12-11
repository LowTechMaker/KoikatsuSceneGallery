namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Coalesces repeated notifications during a bulk mutation into at most a single
/// notification when the outermost deferral scope exits.
/// </summary>
internal sealed class NotificationBatcher
{
    private readonly Action _notify;
    private int _depth;
    private bool _dirty;

    public NotificationBatcher(Action notify)
    {
        ArgumentNullException.ThrowIfNull(notify);
        _notify = notify;
    }

    public bool IsDeferred => _depth > 0;

    public void Notify()
    {
        if (_depth > 0)
        {
            _dirty = true;
            return;
        }

        _notify();
    }

    public IDisposable Defer()
    {
        _depth++;
        return new Scope(this);
    }

    private void EndScope()
    {
        if (_depth == 0)
            return;

        _depth--;
        if (_depth == 0 && _dirty)
        {
            _dirty = false;
            _notify();
        }
    }

    private sealed class Scope(NotificationBatcher owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.EndScope();
        }
    }
}
