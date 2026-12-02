namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Owns the application-wide shutdown signal (<see cref="ShutdownToken"/>)
/// used by startup and background tasks to abort cleanly on exit.
/// </summary>
public sealed class AppLifetime : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private int _signaled;
    private int _disposed;

    public CancellationToken ShutdownToken => _cts.Token;

    public bool IsShuttingDown => Volatile.Read(ref _signaled) != 0;

    public void SignalShutdown()
    {
        if (Interlocked.Exchange(ref _signaled, 1) != 0) return;
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        SignalShutdown();
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Dispose();
    }
}
