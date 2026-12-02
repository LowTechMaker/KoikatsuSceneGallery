using System.Runtime.InteropServices;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Serializes modal dialog execution through a single gate, prevents re-entrancy,
/// and turns WinUI host <see cref="COMException"/> failures into logged cancellations.
/// </summary>
public sealed class DialogGate(IAppLogger logger) : IDisposable
{
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AsyncLocal<bool> _inScope = new();
    private int _disposed;

    public bool IsDialogOpen => Volatile.Read(ref _disposed) == 0 && _gate.CurrentCount == 0;

    public async Task<TResult?> RunAsync<TResult>(
        Func<CancellationToken, Task<TResult?>> showAsync,
        string operation,
        CancellationToken ct = default) where TResult : struct
    {
        ArgumentNullException.ThrowIfNull(showAsync);

        if (Volatile.Read(ref _disposed) != 0)
            return null;

        if (_inScope.Value)
        {
            _logger.LogError(
                $"{operation}.Reentrancy",
                new InvalidOperationException("A ContentDialog cannot be opened while already inside an active dialog scope."));
            return null;
        }

        if (ct.IsCancellationRequested)
            return null;

        var acquired = false;
        try
        {
            await _gate.WaitAsync(ct);
            acquired = true;

            if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested)
                return null;

            _inScope.Value = true;
            try
            {
                return await showAsync(ct);
            }
            finally
            {
                _inScope.Value = false;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
        {
            return null;
        }
        catch (COMException ex)
        {
            _logger.LogError(operation, ex);
            return null;
        }
        finally
        {
            if (acquired)
            {
                try { _gate.Release(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _gate.Dispose();
    }
}
