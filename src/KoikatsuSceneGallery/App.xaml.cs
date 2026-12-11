using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery;

public partial class App : Application
{
    public static AppServiceRegistry Services { get; } = new();

    private readonly IAppLogger _logger = new CrashLogLogger();
    private readonly SettingsService _settingsService = new();
    private readonly ThumbnailPriorityScheduler _thumbnailScheduler = new();
    // Cache-only thumbnail probes: small JPG reads that keep running while the
    // user scrolls, separate from the source-PNG generation workers.
    private readonly ThumbnailPriorityScheduler _thumbnailProbeScheduler = new(
        capacity: AppLimits.ThumbnailCacheProbeQueue,
        workerCount: AppLimits.ThumbnailCacheProbeWorkers);
    private readonly DialogService _dialogService;
    private readonly AppLifetime _appLifetime = new();
    private readonly BackgroundActivityCenter _activityCenter = new();
    private ThumbnailCacheService _thumbnailCacheService = null!;
    private MainWindow? _mainWindow;

    public CancellationToken AppShutdownToken => _appLifetime.ShutdownToken;

    public App()
    {
        InitializeLibraryServices();
        InitializePluginHost();
        _dialogService = new DialogService(_logger, () => _mainWindow?.Content?.XamlRoot);
        // One read of the config for start-up: the theme now, the rest in OnLaunchedAsync.
        var startupConfig = _settingsService.LoadStartupConfigSync();
        // The language is applied in Program.Main, before Application.Start: an
        // override here would arrive after MRT Core and XAML had already resolved
        // the language list for x:Uid and for WinUI's own strings.
        if (string.Equals(startupConfig.Theme, "light", StringComparison.OrdinalIgnoreCase))
            RequestedTheme = ApplicationTheme.Light;
        else if (string.Equals(startupConfig.Theme, "dark", StringComparison.OrdinalIgnoreCase))
            RequestedTheme = ApplicationTheme.Dark;
        InitializeComponent();

        // No debugger is attached in a packaged-zip test build, so route every
        // flavour of unhandled exception to a crash log the tester can hand back.
        // UI-thread exceptions are also marked handled so a single bad operation
        // (e.g. decoding one corrupt scene) doesn't take down the whole window.
        // XAML puts the reason for a native failure in the args' own Message,
        // not on the exception: a COMException out of MeasureOverride carries
        // only the HRESULT, while Message says what the layout engine was
        // refusing to do. Handled stops the managed rethrow but not a fail-fast
        // that XAML has already stowed, so this is a record, not a rescue.
        UnhandledException += (_, e) =>
        {
            _logger.LogError("UI", e.Exception, e.Message);
            e.Handled = true;
        };

        // Names the elements taking part when a layout never settles. Costs
        // nothing until one does.
        DebugSettings.LayoutCycleTracingLevel = LayoutCycleTracingLevel.High;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            _logger.LogError("Domain", e.ExceptionObject as Exception ?? new InvalidOperationException("Unknown unhandled exception"));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            _logger.LogError("Task", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
        => UiEventGuard.Run(_logger, "App.OnLaunched", () => OnLaunchedAsync(args));

    private async Task OnLaunchedAsync(LaunchActivatedEventArgs args)
    {
        // A start from the taskbar's jump list: start the game and quit, no window.
        if (await LauncherJumpList.TryQuickLaunchAsync(
                LauncherJumpList.LaunchArguments(args.Arguments),
                Path.Combine(AppPaths.LocalFolder, AppFiles.LauncherState),
                _logger))
        {
            Exit();
            return;
        }

        SettingsService.ConfigData? config = null;
        try
        {
            // Read once in the constructor (for the language); taken over here rather
            // than read again (startup performance phase 2).
            config = _settingsService.TakeStartupConfig() ?? await _settingsService.LoadConfigAsync();

            // The saved UI language override was already applied synchronously
            // in App() before InitializeComponent() loaded XAML/MRT resources.

            _thumbnailCacheService = new ThumbnailCacheService(_logger, config.CacheFolderPath);
        }
        catch (Exception ex)
        {
            // A bad config or cache path must not stop the window from opening,
            // otherwise the app can become permanently unlaunchable.
            _logger.LogError("OnLaunched", ex);
            _thumbnailCacheService ??= new ThumbnailCacheService(_logger, null);
        }

        var shutdownToken = AppShutdownToken;

        // The plugins load off the UI thread, a few at a time, beside everything below
        // and the window (startup performance phase 2). The language is handed over at
        // load, so a plugin's first request is already in the language the user reads.
        // Manifests are read without loading; a broken plugin is recorded as Failed and
        // never stops the window from opening.
        var pluginLoad = _pluginService.LoadAsync(UiText.Get("Meta_LanguageTag"), shutdownToken);

        // The launcher page is the first page: its installs load now, beside the
        // plugins and the view models, so the first frame usually has them already.
        StartLauncher(config);

        // Built-ins sort after installed plugins whenever either registers.
        _pluginService.RegisterBuiltIn(LocalSourceProvider.OwnerId, new LocalSourceProvider(_localSourceRegistry));
        var capabilities = _pluginService.Capabilities;
        // Live views of the registry, not snapshots: the services keeping them are built
        // before the plugins finish, and must see the plugins' sources once they do.
        var artworkSources = new LiveCapabilityList<IArtworkSource>(capabilities);
        var authorSources = new LiveCapabilityList<IAuthorSource>(capabilities);
        var reverseImageSearchSources = new LiveCapabilityList<IReverseImageSearch>(capabilities);

        var dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        RegisterCoreServices();
        var library = AssembleLibraryModule(config, dispatcherQueue, shutdownToken);
        var import = AssembleImportModule(library, artworkSources, authorSources, reverseImageSearchSources, dispatcherQueue);
        var modUpdates = AssembleModUpdatesModule(library.SettingsViewModel);
        var (launcher, launcherViewModel) = AssembleLauncherModule();
        var studioCompanion = RegisterStudioCompanion(library, launcher, dispatcherQueue);

        ApplyCornerStyle(library.SettingsViewModel.SquareCorners);
        _mainWindow = new MainWindow();

        List<ShutdownParticipant> shutdownParticipants =
        [
            new(() => Task.WhenAll(library.CharacterGalleryViewModel.StopMetadataAsync(), _characterMetadataService.StopAsync()),
                _characterMetadataService.DisposePersistence, "CharacterMetadata"),
            new(() => Task.WhenAll(library.CoordinateGalleryViewModel.StopMetadataAsync(), _coordinateMetadataService.StopAsync()),
                _coordinateMetadataService.DisposePersistence, "CoordinateMetadata"),
            new(() => Task.WhenAll(library.GalleryViewModel.StopMetadataAsync(), _sceneMetadataService.StopAsync()),
                _sceneMetadataService.DisposePersistence, "SceneMetadata"),
            new(_sceneCardCacheService.StopAsync, _sceneCardCacheService.Dispose, "SceneCardCache"),
            new(_characterCardCacheService.StopAsync, _characterCardCacheService.Dispose, "CharacterCardCache"),
            new(_coordinateCardCacheService.StopAsync, _coordinateCardCacheService.Dispose, "CoordinateCardCache"),
            new(launcher.StopAsync, () => { launcherViewModel.Dispose(); launcher.Dispose(); }, "Launcher"),
            // Before UsageRecords and CardStates: an inbox event being applied finishes its usage and state writes first.
            new(studioCompanion.StopAsync, studioCompanion.Dispose, "StudioCompanion"),
            new(async () => { await studioCompanion.StopAsync().ConfigureAwait(false); await library.UsageRecordService.StopAsync().ConfigureAwait(false); },
                library.UsageRecordService.Dispose, "UsageRecords"),
            new(library.SettingsViewModel.FlushAsync, library.SettingsViewModel.Dispose, "Settings"),
            new(modUpdates.StopAsync, modUpdates.Dispose, "ModUpdates"),
            new(async () => { await studioCompanion.StopAsync().ConfigureAwait(false); await library.CardStates.StopAsync().ConfigureAwait(false); },
                library.CardStates.Dispose, "CardStates"),
            // Registered only once the plugins have loaded (AddPluginServices), maybe
            // never: looked up when shutdown runs, not now.
            new(() => Services.GetService<ArtworkRefetchService>()?.StopAsync() ?? Task.CompletedTask,
                () => Services.GetService<ArtworkRefetchService>()?.Dispose(), "ArtworkRefetch"),
        ];
        var metadataShutdown = new ShutdownCoordinator(
            shutdownParticipants, ex => _logger.LogError("App.MetadataShutdown", ex));
        var closing = false;
        var closeAllowed = false;
        _mainWindow.AppWindow.Closing += async (_, args) =>
        {
            if (closeAllowed) return;
            args.Cancel = true;
            if (closing) return;
            closing = true;
            _appLifetime.SignalShutdown();
            try
            {
                // Names what the close waited on, so a slow close can be traced to its service.
                if (!await metadataShutdown.WaitAsync(AppTiming.ShutdownWait))
                    _logger.LogError("App.MetadataShutdownTimeout", new TimeoutException(
                        "Still stopping after " + AppTiming.ShutdownWait.TotalSeconds + " s: " + string.Join(", ", metadataShutdown.PendingNames())));
            }
            catch (Exception ex) { _logger.LogError("App.MetadataShutdown", ex); }
            try
            {
                // Stops a load still running, then disposes every plugin within its own
                // shared deadline (PluginLifecycle); plugins that miss it are logged and
                // left running, never awaited further.
                await _pluginService.ShutdownAsync();
            }
            catch (Exception ex) { _logger.LogError("App.PluginShutdown", ex); }
            finally
            {
                closeAllowed = true;
                _mainWindow.Close();
            }
        };
        _mainWindow.Closed += (_, _) =>
        {
            // Cancel AppShutdownToken without disposing AppLifetime's CTS so detached
            // startup tasks checking or linking the token never observe ObjectDisposedException.
            _appLifetime.SignalShutdown();
            // Programmatic destruction can bypass AppWindow.Closing. Start the same
            // cleanup without claiming that an exiting process will await it.
            metadataShutdown.Start().Observe(_logger, "App.MetadataShutdown");
            DisposeLibraryServices(library);
            _thumbnailScheduler.Dispose();
            _thumbnailProbeScheduler.Dispose();
            _dialogService.Dispose();
            // Normally already done in Closing; same task when it was.
            _pluginService.ShutdownAsync().Observe(_logger, "App.PluginShutdown");
        };
        _mainWindow.Activate();
        studioCompanion.Start();
        modUpdates.Start();

        _pluginService.SetTextDialog((title, message, placeholder, ct) =>
            ShowInputDialogAsync(dispatcherQueue, title, message, placeholder, ct));

        // Not needed for the first frame, so not all at second 0: the scenes first (the
        // launcher's wall and the recommendations), then the libraries without a card
        // cache and the upkeep, one after another (startup performance phase 2). A page
        // the user opens sooner loads its own library at once, as before.
        StaggeredWarmup.RunAsync(
            [
                new("scenes", TimeSpan.Zero, _ => library.AuthorSourceCoordinator.WarmUpScenesAsync()),
                new("characters", WarmupGap, _ => library.AuthorSourceCoordinator.WarmUpCharactersAsync()),
                new("coordinates", WarmupGap, _ => library.AuthorSourceCoordinator.WarmUpCoordinatesAsync()),
                new("thumbnail-cache", WarmupGap, ct => MaintainThumbnailCacheAsync(_thumbnailCacheService, ct)),
                new("installed-mods", WarmupGap, WarmUpInstalledModsAsync),
            ],
            (step, ex) => _logger.LogError($"Startup.Warmup.{step}", ex),
            shutdownToken).Observe(_logger, "Startup.Warmup");

        await CompletePluginStartupAsync(
            pluginLoad,
            library.SettingsViewModel,
            library.CardStates,
            import.ImportService,
            import.LocalImportViewModel,
            import.ExecutionCoordinator,
            dispatcherQueue,
            shutdownToken);
    }

    private void RegisterCoreServices()
    {
        Services.Add(_logger);
        // The services built on plugins are added later (AddPluginServices); this says when.
        Services.Add(new PluginServicesReadiness());
        Services.Add(_appLifetime);
        Services.Add<IBackgroundActivityCenter>(_activityCenter);
        Services.Add<IDialogService>(_dialogService);
        Services.Add(_settingsService);
        Services.Add(_thumbnailCacheService);
        Services.Add(_thumbnailScheduler);
        Services.Add(_pluginService);
    }

    /// <summary>The pause between start-up steps that are not needed for the first frame.</summary>
    private static readonly TimeSpan WarmupGap = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Sweeps orphaned temporary files and trims the thumbnail cache to its limit, off
    /// the UI thread; a step of the staggered warm-up rather than a race with the
    /// first scans.
    /// </summary>
    private Task MaintainThumbnailCacheAsync(ThumbnailCacheService thumbnailCacheService, CancellationToken ct)
        => Task.Run(() =>
        {
            var minAge = ThumbnailCacheService.DefaultOrphanTempMinAge;
            ThumbnailCacheMaintenance.SweepOrphanTempFiles(
                thumbnailCacheService.CacheFolder,
                minAge,
                (ex, file) => _logger.LogError("Startup.SweepCacheTemp", ex, file),
                ct);
            ThumbnailCacheMaintenance.SweepOrphanTempFiles(
                AppPaths.LocalFolder,
                minAge,
                (ex, file) => _logger.LogError("Startup.SweepLocalTemp", ex, file),
                ct);
            ThumbnailCacheMaintenance.EnforceSizeLimit(
                thumbnailCacheService.CacheFolder,
                ThumbnailCacheService.DefaultMaxCacheBytes,
                (ex, file) => _logger.LogError("Startup.EvictThumbnailCache", ex, file),
                ct);
        }, ct);

    /// <summary>
    /// The "square corners" setting: every corner radius the app and WinUI's own
    /// control templates read is a resource, so setting them to zero here,
    /// before the window exists, squares every corner. Resources are read when
    /// an element is created, hence a restart to switch.
    /// </summary>
    private void ApplyCornerStyle(bool square)
    {
        if (!square) return;
        var zero = new CornerRadius(0);
        foreach (var key in new[]
        {
            "ControlCornerRadius", "OverlayCornerRadius",
            "SurfaceCornerRadius", "LargeCornerRadius",
            "MediaTileCornerRadius", "MediaOverlayBadgeCornerRadius",
        })
        {
            Resources[key] = zero;
        }
    }
}
