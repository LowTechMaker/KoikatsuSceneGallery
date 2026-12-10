using System.Diagnostics;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery;

public partial class App : Application
{
    public static AppServiceRegistry Services { get; } = new();

    private readonly IAppLogger _logger = new CrashLogLogger();
    private readonly UserCardRatingStore _userCardRatings = new();
    private readonly SettingsService _settingsService = new();
    private readonly SceneCardService _sceneCardService = new();
    private readonly CharacterAnnotationStore _characterAnnotations = new();
    private readonly CharacterCardService _characterCardService;
    private readonly CoordinateCardService _coordinateCardService = new();
    private readonly SceneCardCacheService _sceneCardCacheService;
    private readonly CharacterCardCacheService _characterCardCacheService;
    private readonly CoordinateCardCacheService _coordinateCardCacheService;
    private readonly SceneMetadataService _sceneMetadataService;
    private readonly CharacterMetadataService _characterMetadataService;
    private readonly CoordinateMetadataService _coordinateMetadataService;
    private readonly ThumbnailPriorityScheduler _thumbnailScheduler = new();
    // Cache-only thumbnail probes: small JPG reads that keep running while the
    // user scrolls, separate from the source-PNG generation workers.
    private readonly ThumbnailPriorityScheduler _thumbnailProbeScheduler = new(
        capacity: AppLimits.ThumbnailCacheProbeQueue,
        workerCount: AppLimits.ThumbnailCacheProbeWorkers);
    private readonly PluginService _pluginService;
    private readonly LocalSourceRegistry _localSourceRegistry;
    private readonly DialogService _dialogService;
    private readonly AppLifetime _appLifetime = new();
    private readonly BackgroundActivityCenter _activityCenter = new();
    /// <summary>Built and loading as soon as the config is read, before the plugins (see StartLauncher).</summary>
    private LauncherService? _launcher;
    private ThumbnailCacheService _thumbnailCacheService = null!;
    private MainWindow? _mainWindow;

    public CancellationToken AppShutdownToken => _appLifetime.ShutdownToken;

    public App()
    {
        _characterCardService = new CharacterCardService(_characterAnnotations);
        _sceneCardCacheService = new SceneCardCacheService(_logger);
        _characterCardCacheService = new CharacterCardCacheService(_logger);
        _coordinateCardCacheService = new CoordinateCardCacheService(_logger);
        _sceneMetadataService = new SceneMetadataService(_logger);
        _characterMetadataService = new CharacterMetadataService(_logger);
        _coordinateMetadataService = new CoordinateMetadataService(_logger);
        _pluginService = new PluginService(
            _logger,
            Path.Combine(AppPaths.LocalFolder, AppFiles.PluginsFolder));
        _localSourceRegistry = new LocalSourceRegistry(_logger);
        _dialogService = new DialogService(_logger, () => _mainWindow?.Content?.XamlRoot);
        // One read of the config for start-up: language and theme now, the rest in OnLaunchedAsync.
        var startupConfig = _settingsService.LoadStartupConfigSync();
        AppLanguage.ApplyStartup(SettingsService.LanguageOf(startupConfig), _logger);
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

        var dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        var thumbnailBitmapCache = new ThumbnailBitmapCache(
            _thumbnailCacheService, _logger, dispatcherQueue, shutdownToken: AppShutdownToken);

        var authorInfoService = new AuthorInfoService(
            _pluginService,
            dispatcherQueue,
            _logger);

        var postSidecarCache = new PostSidecarCache();
        GalleryViewModel? galleryViewModel = null;
        var settingsViewModel = new SettingsViewModel(
            _settingsService,
            _thumbnailCacheService,
            () => _mainWindow,
            () => galleryViewModel,
            _logger);
        settingsViewModel.Load(config ?? new SettingsService.ConfigData());
        galleryViewModel = new GalleryViewModel(
            _sceneCardService,
            _settingsService,
            _thumbnailCacheService,
            _sceneMetadataService,
            _sceneCardCacheService,
            settingsViewModel,
            _pluginService,
            _thumbnailScheduler,
            new SceneRatingResolver(
                _pluginService.Capabilities, _userCardRatings, _logger, postSidecarCache, AppShutdownToken),
            _logger,
            _thumbnailProbeScheduler);
        var characterGalleryViewModel = new CharacterGalleryViewModel(
            _characterCardService,
            _settingsService,
            _thumbnailCacheService,
            _characterMetadataService,
            _characterCardCacheService,
            settingsViewModel,
            _thumbnailScheduler,
            _logger,
            _thumbnailProbeScheduler);
        var coordinateGalleryViewModel = new CoordinateGalleryViewModel(
            _coordinateCardService,
            _settingsService,
            _thumbnailCacheService,
            _coordinateMetadataService,
            _coordinateCardCacheService,
            settingsViewModel,
            _thumbnailScheduler,
            _logger,
            _thumbnailProbeScheduler);
        // Shared by the online import page and the local collection page: one
        // library scan between them, and one execution coordinator, which
        // serializes transactions so two of them never move files into the
        // same author folder at once.
        var postMetadataStore = new PostMetadataStore();
        // An import (or an unbind) changed a sidecar: the parsed copies the rating
        // resolver and the tag cloud share are out of date. Both live as long as the app.
        postMetadataStore.SidecarsChanged += _ => postSidecarCache.Invalidate();
        var libraryFileCache = new LibraryFileCache();
        var executionCoordinator = new ImportExecutionCoordinator(
            new ImportTransactionExecutor(postMetadataStore).ExecuteTransactionAsync,
            action => dispatcherQueue.TryEnqueue(() => action()));

        // Local import works with no online import plugin installed, so it is
        // built unconditionally, on its own ImportService instance. Sharing one
        // would let the two pages' destination resolutions replace each other:
        // ImportResolutionCoordinator keeps a single pending request.
        var localImportViewModel = new LocalImportViewModel(
            new ImportService(
                artworkSources,
                authorSources,
                reverseImageSearch: null,
                _settingsService.LoadConfigAsync,
                _logger,
                postMetadataStore,
                libraryFileCache),
            executionCoordinator,
            _localSourceRegistry,
            authorInfoService,
            _thumbnailCacheService,
            dispatcherQueue,
            _logger,
            _activityCenter);

        var authorsViewModel = new AuthorsViewModel(
            authorInfoService,
            dispatcherQueue,
            settingsViewModel,
            _thumbnailCacheService,
            galleryViewModel,
            characterGalleryViewModel,
            coordinateGalleryViewModel,
            _localSourceRegistry,
            _activityCenter);
        var authorSourceCoordinator = new AuthorSourceCoordinator(
            _localSourceRegistry,
            authorInfoService,
            settingsViewModel,
            galleryViewModel,
            characterGalleryViewModel,
            coordinateGalleryViewModel);
        authorSourceCoordinator.Initialize();

        RegisterServices(
            authorInfoService,
            settingsViewModel,
            galleryViewModel,
            characterGalleryViewModel,
            coordinateGalleryViewModel,
            authorsViewModel,
            localImportViewModel,
            authorSourceCoordinator,
            postSidecarCache,
            thumbnailBitmapCache);

        ApplyCornerStyle(settingsViewModel.SquareCorners);
        _mainWindow = new MainWindow();
        var launcher = Services.GetRequiredService<LauncherService>();
        var launcherViewModel = Services.GetRequiredService<LauncherViewModel>();
        var usageRecordService = Services.GetRequiredService<UsageRecordService>();
        var cardStates = Services.GetRequiredService<CardStateService>();
        var studioCompanion = Services.GetRequiredService<StudioCompanionService>();
        var modUpdates = Services.GetRequiredService<ModUpdateService>();
        List<ShutdownParticipant> shutdownParticipants =
        [
            new(() => Task.WhenAll(characterGalleryViewModel.StopMetadataAsync(), _characterMetadataService.StopAsync()),
                _characterMetadataService.DisposePersistence, "CharacterMetadata"),
            new(() => Task.WhenAll(coordinateGalleryViewModel.StopMetadataAsync(), _coordinateMetadataService.StopAsync()),
                _coordinateMetadataService.DisposePersistence, "CoordinateMetadata"),
            new(() => Task.WhenAll(galleryViewModel.StopMetadataAsync(), _sceneMetadataService.StopAsync()),
                _sceneMetadataService.DisposePersistence, "SceneMetadata"),
            new(_sceneCardCacheService.StopAsync, _sceneCardCacheService.Dispose, "SceneCardCache"),
            new(_characterCardCacheService.StopAsync, _characterCardCacheService.Dispose, "CharacterCardCache"),
            new(_coordinateCardCacheService.StopAsync, _coordinateCardCacheService.Dispose, "CoordinateCardCache"),
            new(launcher.StopAsync, () => { launcherViewModel.Dispose(); launcher.Dispose(); }, "Launcher"),
            // Before UsageRecords and CardStates: an inbox event being applied finishes its usage and state writes first.
            new(studioCompanion.StopAsync, studioCompanion.Dispose, "StudioCompanion"),
            new(async () => { await studioCompanion.StopAsync().ConfigureAwait(false); await usageRecordService.StopAsync().ConfigureAwait(false); },
                usageRecordService.Dispose, "UsageRecords"),
            new(settingsViewModel.FlushAsync, settingsViewModel.Dispose, "Settings"),
            new(modUpdates.StopAsync, modUpdates.Dispose, "ModUpdates"),
            new(async () => { await studioCompanion.StopAsync().ConfigureAwait(false); await cardStates.StopAsync().ConfigureAwait(false); },
                cardStates.Dispose, "CardStates"),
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
            _sceneCardService.Dispose();
            _characterCardService.Dispose();
            _coordinateCardService.Dispose();
            authorInfoService.Dispose();
            thumbnailBitmapCache.Dispose();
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
                new("scenes", TimeSpan.Zero, _ => authorSourceCoordinator.WarmUpScenesAsync()),
                new("characters", WarmupGap, _ => authorSourceCoordinator.WarmUpCharactersAsync()),
                new("coordinates", WarmupGap, _ => authorSourceCoordinator.WarmUpCoordinatesAsync()),
                new("thumbnail-cache", WarmupGap, ct => MaintainThumbnailCacheAsync(_thumbnailCacheService, ct)),
                new("installed-mods", WarmupGap, WarmUpInstalledModsAsync),
            ],
            (step, ex) => _logger.LogError($"Startup.Warmup.{step}", ex),
            shutdownToken).Observe(_logger, "Startup.Warmup");

        await CompletePluginStartupAsync(
            pluginLoad,
            settingsViewModel,
            cardStates,
            localImportViewModel,
            executionCoordinator,
            postMetadataStore,
            libraryFileCache,
            dispatcherQueue,
            shutdownToken);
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
    /// Once the plugins have loaded: the services built on them (online import, author
    /// posts, re-fetching), registered now that the capability lists are complete, then
    /// the readiness signal for the window and pages that looked for them earlier, then
    /// the update check, which asks the loaded plugins. Nothing here when the app closed
    /// in the meantime.
    /// </summary>
    private async Task CompletePluginStartupAsync(
        Task pluginLoad,
        SettingsViewModel settingsViewModel,
        CardStateService cardStates,
        LocalImportViewModel localImportViewModel,
        ImportExecutionCoordinator executionCoordinator,
        PostMetadataStore postMetadataStore,
        LibraryFileCache libraryFileCache,
        DispatcherQueue dispatcherQueue,
        CancellationToken shutdownToken)
    {
        try
        {
            await pluginLoad;
        }
        catch (Exception ex)
        {
            _logger.LogError("Plugins", ex);
        }
        if (shutdownToken.IsCancellationRequested) return;

        try
        {
            AddPluginServices(settingsViewModel, cardStates, localImportViewModel, executionCoordinator,
                postMetadataStore, libraryFileCache, dispatcherQueue);
        }
        catch (Exception ex)
        {
            _logger.LogError("Plugins.Services", ex);
        }
        finally
        {
            // Whatever happened: what waits on it shows what there is, never waits on.
            Services.GetRequiredService<PluginServicesReadiness>().MarkReady();
        }

        // The plugins' update check runs with the plugin and zipmod update check from here on: once now,
        // then with the daily check and the updates page's button, under the same activity and page.
        Services.GetRequiredService<ModUpdateService>().AttachAppPluginCheck(CheckAppPluginUpdatesAsync);
    }

    /// <summary>Checks SceneGallery's own plugins for newer versions; the plugin list (Settings) shows them too.</summary>
    private async Task<IReadOnlyList<AppPluginUpdate>> CheckAppPluginUpdatesAsync(CancellationToken ct)
    {
        var plugins = _pluginService.Plugins;
        var updates = await Task.Run(() => new PluginUpdateChecker(_logger).CheckUpdatesAsync(
            plugins,
            _pluginService.Capabilities.All<IUpdateSource>(),
            ct), ct).ConfigureAwait(false);
        if (updates.Count > 0) _pluginService.ApplyUpdateInfo(updates);
        var found = new List<AppPluginUpdate>();
        foreach (var plugin in plugins)
        {
            if (updates.TryGetValue(plugin.Id, out var info) && info.Version is { } version)
                found.Add(new AppPluginUpdate(plugin.Id, plugin.Name, plugin.Version, version, info.DownloadUrl, info.Changelog));
        }
        return found;
    }

    /// <summary>
    /// The services that exist only with an online import plugin: as before, decided by
    /// whether any plugin offers artwork, only now after the plugins have loaded.
    /// </summary>
    private void AddPluginServices(
        SettingsViewModel settingsViewModel,
        CardStateService cardStates,
        LocalImportViewModel localImportViewModel,
        ImportExecutionCoordinator executionCoordinator,
        PostMetadataStore postMetadataStore,
        LibraryFileCache libraryFileCache,
        DispatcherQueue dispatcherQueue)
    {
        var capabilities = _pluginService.Capabilities;
        var artworkSources = capabilities.All<IArtworkSource>();
        if (artworkSources.Count == 0) return;
        var authorSources = capabilities.All<IAuthorSource>();

        var importService = new ImportService(
            artworkSources,
            authorSources,
            capabilities.All<IReverseImageSearch>().FirstOrDefault(),
            _settingsService.LoadConfigAsync,
            _logger,
            postMetadataStore,
            libraryFileCache);
        var importViewModel = new ImportViewModel(
            importService,
            executionCoordinator,
            _settingsService,
            capabilities,
            dispatcherQueue,
            _logger,
            _activityCenter);
        importViewModel.Execution.FileCommittedRatings = (paths, items) => FileCommittedRatingsAsync(cardStates, paths, items);

        Services.Add(importService);
        // Giving a library card its source later uses the import rules for
        // where it goes, so it exists only when import does.
        Services.Add(new LibraryCardReidentifier(
            importService, settingsViewModel, _userCardRatings, cardStates, _logger));
        // Moving the library to the three-level layout uses the import
        // settings and plugins for its folder names, like the line above.
        Services.Add(new LibraryLayoutMigrationService(
            importService, cardStates, _userCardRatings, _characterAnnotations, _localSourceRegistry,
            Services.GetRequiredService<LibraryRegistry>(),
            _sceneCardService, _characterCardService, _coordinateCardService,
            () => importViewModel is { IsImporting: true } or { Intake.IsAnalyzing: true } || localImportViewModel.IsImporting,
            _logger,
            _activityCenter));
        Services.Add(importViewModel);

        if (authorSources.Count == 0) return;
        var authorPostService = new AuthorPostService(
            artworkSources,
            authorSources,
            _settingsService,
            _logger);
        Services.Add(authorPostService);
        Services.Add(new ArtworkRefetchService(
            authorPostService,
            dispatcherQueue,
            _logger,
            // The tag cloud is read from the sidecars this rewrites.
            () => Services.GetRequiredService<TagCloudService>().BuildAsync(forceRefresh: true)
                .Observe(_logger, "ArtworkRefetch.RebuildTagCloud"),
            activities: _activityCenter));
    }

    /// <summary>
    /// A rating that could not be recorded leaves an R-18 card reading as G, which
    /// nothing on screen would otherwise show; the toast stays until dismissed.
    /// </summary>
    private static async Task FileCommittedRatingsAsync(
        CardStateService cardStates, IReadOnlyList<string> paths, IEnumerable<Models.ImportItem> items)
    {
        var failed = await cardStates.FileImportedRatingsAsync(paths, items);
        if (failed > 0)
            AppToast.Show(string.Format(UiText.Get("Import_RatingsNotSaved"), failed),
                InfoBarSeverity.Warning, key: "import-ratings", sticky: true);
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

    private void RegisterServices(
        AuthorInfoService authorInfoService,
        SettingsViewModel settingsViewModel,
        GalleryViewModel galleryViewModel,
        CharacterGalleryViewModel characterGalleryViewModel,
        CoordinateGalleryViewModel coordinateGalleryViewModel,
        AuthorsViewModel authorsViewModel,
        LocalImportViewModel localImportViewModel,
        AuthorSourceCoordinator authorSourceCoordinator,
        PostSidecarCache postSidecarCache,
        ThumbnailBitmapCache thumbnailBitmapCache)
    {
        Services.Add(_logger);
        // The services built on plugins are added later (AddPluginServices); this says when.
        Services.Add(new PluginServicesReadiness());
        Services.Add(_appLifetime);
        Services.Add<IBackgroundActivityCenter>(_activityCenter);
        Services.Add<IDialogService>(_dialogService);
        Services.Add(_settingsService);
        Services.Add(_sceneCardService);
        Services.Add(_characterCardService);
        Services.Add(_coordinateCardService);
        Services.Add(_thumbnailCacheService);
        Services.Add(thumbnailBitmapCache);
        Services.Add(_thumbnailScheduler);
        Services.Add(_sceneCardCacheService);
        Services.Add(_characterCardCacheService);
        Services.Add(_coordinateCardCacheService);
        Services.Add(_sceneMetadataService);
        Services.Add(_characterMetadataService);
        Services.Add(_characterAnnotations);
        Services.Add(_coordinateMetadataService);
        Services.Add(_pluginService);
        Services.Add(_localSourceRegistry);
        Services.Add(authorInfoService);
        Services.Add(settingsViewModel);
        Services.Add(galleryViewModel);
        Services.Add(characterGalleryViewModel);
        Services.Add(coordinateGalleryViewModel);
        var libraryRegistry = LibraryRegistry.Create(settingsViewModel, galleryViewModel,
            characterGalleryViewModel, coordinateGalleryViewModel);
        foreach (var library in libraryRegistry.All)
        {
            var target = library;
            target.ViewModel.ConfigureScanActivity(
                _activityCenter,
                $"scan:{target.Kind}",
                () => UiText.Format("Activity_LibraryScan", target.Title));
        }
        Services.Add(libraryRegistry);
        // Resolved lazily through the registry rather than captured here: the
        // card collections are rebuilt by every scan, so the lookup has to be
        // taken fresh at the moment a card is dragged out.
        Services.Add(postSidecarCache);
        Services.Add(new TagCloudService(
            Services.GetRequiredService<LibraryRegistry>(), _pluginService.Capabilities, _logger, postSidecarCache));
        Services.Add(new TagDictionaryService(_pluginService.Capabilities, _logger));
        Services.Add(_userCardRatings);
        Services.Add(new InstalledModService(_settingsService.LoadConfigAsync, _logger, () => settingsViewModel.ModAnalysisEnabled));
        // Plugin and zipmod updates from GitHub and mod mirrors; started with the window (OnLaunchedAsync).
        Services.Add(new ModUpdateService(settingsViewModel, Services.GetRequiredService<InstalledModService>(), _activityCenter, _logger));
        // Built and already loading since the config was read (StartLauncher).
        var launcher = _launcher ?? throw new InvalidOperationException("The launcher starts before the services are registered.");
        Services.Add(launcher);
        Services.Add(new LauncherViewModel(
            launcher,
            _logger,
            activities: _activityCenter,
            healthCheckTitle: () => UiText.Get("Activity_LauncherHealthCheck")));
        LauncherJumpList.Attach(launcher, _logger);
        var cardStates = new CardStateService(new CardStateStore(), settingsViewModel, _logger);
        Services.Add(cardStates);
        // The galleries hide "not for me" cards themselves; they only need to
        // be told which those are and when that changed.
        foreach (var library in Services.GetRequiredService<LibraryRegistry>().All)
        {
            var gallery = library.ViewModel;
            gallery.IsHiddenCard = path => cardStates.Has(path, CardFlag.Hidden);
            cardStates.StateChanged += _ => gallery.RefreshHiddenCards();
        }
        // A scene's rating falls back to the rating it was filed under when no
        // rating folder says it (the three-level layout has none). The state
        // files can load after the cards, and a filed rating can be written
        // while the gallery is open, so both refresh it.
        galleryViewModel.FiledRatingOf = cardStates.FiledRatingOf;
        localImportViewModel.FileCommittedRatings = (paths, items) => FileCommittedRatingsAsync(cardStates, paths, items);
        cardStates.StateChanged += galleryViewModel.RefreshFiledRatings;
        LoadInitialCardStatesAsync(cardStates, galleryViewModel, AppShutdownToken)
            .Observe(_logger, "CardState.InitialLoad");
        var usageRecordService = new UsageRecordService(settingsViewModel, _logger);
        Services.Add(usageRecordService);
        // Titles and tags come from the sidecars the scene ratings already read;
        // author counts from the author index. Neither reads a file per tile.
        // The gallery also brings the app-wide rating filter and the rule it applies.
        Services.Add(new HomeViewModel(Services.GetRequiredService<LibraryRegistry>(), cardStates,
            galleryViewModel.RatingResolver, authorInfoService, galleryViewModel, usageRecordService));
        // The CharaStudio plugin's index and inbox in each game install (SceneGallery-InGamePicker).
        // Started once the window is up (OnLaunchedAsync); stopped with the other services.
        Services.Add(new StudioCompanionService(
            galleryViewModel,
            characterGalleryViewModel,
            coordinateGalleryViewModel,
            cardStates,
            _userCardRatings,
            launcher,
            settingsViewModel,
            _thumbnailCacheService,
            usageRecordService,
            _activityCenter,
            DispatcherQueue.GetForCurrentThread(),
            _logger,
            postSidecarCache,
            _pluginService.Capabilities));
        Services.Add(authorsViewModel);
        Services.Add(localImportViewModel);
        Services.Add(authorSourceCoordinator);
    }

    private async Task LoadInitialCardStatesAsync(
        CardStateService cardStates,
        GalleryViewModel galleryViewModel,
        CancellationToken ct)
    {
        await cardStates.EnsureLoadedAsync();
        if (ct.IsCancellationRequested) return;

        foreach (var library in Services.GetRequiredService<LibraryRegistry>().All)
            library.ViewModel.RefreshHiddenCards();
        galleryViewModel.RefreshFiledRatings();
    }

    private Task<string?> ShowInputDialogAsync(
        DispatcherQueue dispatcherQueue,
        string title,
        string message,
        string? placeholder,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>();
        var reg = ct.Register(() => tcs.TrySetResult(null));

        if (!dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var xamlRoot = _mainWindow?.Content?.XamlRoot;
                if (xamlRoot is null)
                {
                    tcs.TrySetResult(null);
                    return;
                }

                var textBox = new TextBox
                {
                    PlaceholderText = placeholder ?? "",
                    MinWidth = 360,
                };

                var dialog = new ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = title,
                    Content = new StackPanel
                    {
                        Spacing = 12,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = message,
                                TextWrapping = TextWrapping.Wrap,
                            },
                            textBox,
                        },
                    },
                    PrimaryButtonText = UiText.Get("Common_OK"),
                    CloseButtonText = UiText.Get("Common_Cancel"),
                    DefaultButton = ContentDialogButton.Primary,
                };

                var result = await _dialogService.ShowAsync(dialog, "Plugin.TextInput", ct);
                var value = result == ContentDialogResult.Primary
                    ? textBox.Text?.Trim()
                    : null;
                tcs.TrySetResult(string.IsNullOrWhiteSpace(value) ? null : value);
            }
            catch (Exception ex)
            {
                _logger.LogError("Plugin.TextInput", ex);
                tcs.TrySetResult(null);
            }
            finally
            {
                await reg.DisposeAsync();
            }
        }))
        {
            reg.Dispose();
            tcs.TrySetResult(null);
        }

        return tcs.Task;
    }

}
