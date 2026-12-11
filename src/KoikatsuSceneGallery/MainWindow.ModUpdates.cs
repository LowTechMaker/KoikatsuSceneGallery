using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery;

/// <summary>
/// The plugin and zipmod updates entry: a badge with the number of files (and app plugins) that have a
/// newer version, and a notice when a background check finds new ones.
/// </summary>
public sealed partial class MainWindow
{
    private ModUpdateService? _modUpdates;
    private bool _modUpdatesClosed;

    private void HookModUpdates()
    {
        if (_modUpdates is not null || App.Services.GetService<ModUpdateService>() is not { } service) return;
        _modUpdates = service;
        service.Changed += OnModUpdatesChanged;
        service.UpdatesFound += OnModUpdatesFound;
        UpdateModUpdatesBadge();
    }

    private void CleanupModUpdates()
    {
        _modUpdatesClosed = true;
        if (_modUpdates is null) return;
        _modUpdates.Changed -= OnModUpdatesChanged;
        _modUpdates.UpdatesFound -= OnModUpdatesFound;
        _modUpdates = null;
    }

    // Raised on any thread, by a check the user did not start: the badge alone is easy to miss.
    private void OnModUpdatesFound(int count) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_modUpdatesClosed || _settings.IsSimpleModeHidden("modupdates")) return;
        AppToast.Show(
            UiText.Format("ModUpdates_FoundToast", count),
            InfoBarSeverity.Informational,
            UiText.Get("ModUpdates_FoundToastTitle"),
            key: "mod-updates-found");
    });

    // Raised on any thread.
    private void OnModUpdatesChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_modUpdatesClosed) return;
        UpdateModUpdatesBadge();
    });

    private void UpdateModUpdatesBadge()
    {
        var count = _modUpdates?.UpdateCount ?? 0;
        ModUpdatesNavItem.InfoBadge = count > 0 ? new InfoBadge { Value = count } : null;
        ToolTipService.SetToolTip(ModUpdatesNavItem, count > 0 ? UiText.Format("Nav_ModUpdatesAvailable", count) : null);
    }
}
