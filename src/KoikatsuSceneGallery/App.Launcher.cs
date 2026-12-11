using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;

namespace KoikatsuSceneGallery;

public partial class App
{
    /// <summary>Built and loading as soon as the config is read, before the plugins (see StartLauncher).</summary>
    private LauncherService? _launcher;

    /// <summary>
    /// Builds the launcher and starts reading its installs at once, off the UI thread,
    /// with the game folders straight from the config, before the settings view model
    /// that used to supply them is built. The launcher
    /// keeps its installs in its own file; the first run seeds them from the mod
    /// settings' game folders, which it only reads.
    /// </summary>
    private void StartLauncher(SettingsService.ConfigData? config)
    {
        _launcher = new LauncherService(
            new LauncherStateStore(Path.Combine(AppPaths.LocalFolder, AppFiles.LauncherState)),
            _logger,
            LauncherPlatform.CurrentUserRegistry,
            LauncherPlatform.DisplaySize,
            runsAtLowIntegrity: () => LauncherPlatform.RunsAtLowIntegrity,
            activities: _activityCenter,
            gameRunningTitle: () => UiText.Get("Activity_LauncherRunning"));
        _launcher.LoadAsync(config?.KoikatsuGameFolder, config?.KoikatsuSunshineGameFolder, AppShutdownToken)
            .Observe(_logger, "Launcher.Load");
    }

    private (LauncherService Launcher, LauncherViewModel ViewModel) AssembleLauncherModule()
    {
        // Built and already loading since the config was read (StartLauncher).
        var launcher = _launcher ?? throw new InvalidOperationException("The launcher starts before the services are registered.");
        var launcherViewModel = new LauncherViewModel(
            launcher,
            _logger,
            activities: _activityCenter,
            healthCheckTitle: () => UiText.Get("Activity_LauncherHealthCheck"));
        Services.Add(launcher);
        Services.Add(launcherViewModel);
        LauncherJumpList.Attach(launcher, _logger);
        return (launcher, launcherViewModel);
    }
}
