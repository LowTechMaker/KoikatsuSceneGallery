using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Coordinates modal <see cref="ContentDialog"/> presentation across the app so at most
/// one dialog runs at a time and WinUI overlap/host failures are logged instead of crashing.
/// </summary>
public interface IDialogService
{
    bool IsDialogOpen { get; }

    Task<ContentDialogResult?> ShowAsync(
        ContentDialog dialog,
        string operation = "Dialog.Show",
        CancellationToken ct = default);
}
