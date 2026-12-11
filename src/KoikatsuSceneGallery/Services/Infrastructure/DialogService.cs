using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery.Services;

public sealed class DialogService(
    IAppLogger logger,
    Func<XamlRoot?>? defaultXamlRoot = null) : IDialogService, IDisposable
{
    private readonly IAppLogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly Func<XamlRoot?>? _defaultXamlRoot = defaultXamlRoot;
    private readonly DialogGate _gate = new(logger);

    public bool IsDialogOpen => _gate.IsDialogOpen;

    public Task<ContentDialogResult?> ShowAsync(
        ContentDialog dialog,
        string operation = "Dialog.Show",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        return _gate.RunAsync(token => ShowCoreAsync(dialog, operation, token), operation, ct);
    }

    private async Task<ContentDialogResult?> ShowCoreAsync(
        ContentDialog dialog,
        string operation,
        CancellationToken ct)
    {
        dialog.XamlRoot ??= _defaultXamlRoot?.Invoke();
        if (dialog.XamlRoot is null)
        {
            _logger.LogError(operation, new InvalidOperationException("ContentDialog has no XamlRoot available."));
            return null;
        }

        using var cancelReg = ct.CanBeCanceled
            ? ct.Register(() =>
            {
                if (dialog.DispatcherQueue is { } queue)
                {
                    queue.TryEnqueue(() =>
                    {
                        try { dialog.Hide(); }
                        catch (COMException) { }
                    });
                }
            })
            : default;

        var result = await dialog.ShowAsync();
        return ct.IsCancellationRequested ? null : result;
    }

    public void Dispose() => _gate.Dispose();
}
