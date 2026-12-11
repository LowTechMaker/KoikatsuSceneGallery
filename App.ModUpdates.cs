using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery;

public partial class App
{
    private ModUpdateService AssembleModUpdatesModule(SettingsViewModel settingsViewModel)
    {
        var installed = new InstalledModService(_settingsService.LoadConfigAsync, _logger, () => settingsViewModel.ModAnalysisEnabled);
        Services.Add(installed);
        // Plugin and zipmod updates from GitHub and mod mirrors; started with the window (OnLaunchedAsync).
        var modUpdates = new ModUpdateService(settingsViewModel, installed, _activityCenter, _logger);
        Services.Add(modUpdates);
        return modUpdates;
    }

    /// <summary>
    /// Reads the mods folders once the start-up work has had its turn, so the first card shown
    /// already has an answer instead of "checking". Does nothing with the check turned off.
    /// The last step of the staggered warm-up, which also does the waiting.
    /// </summary>
    private static async Task WarmUpInstalledModsAsync(CancellationToken ct)
    {
        if (Services.GetService<InstalledModService>() is { IsEnabled: true } installed)
            await installed.EnsureScannedAsync(ct).ConfigureAwait(false);
    }
}
