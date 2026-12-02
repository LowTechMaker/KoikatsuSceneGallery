using System.Diagnostics;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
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
    private readonly SceneMetadataService _sceneMetadataService;
    private readonly CharacterMetadataService _characterMetadataService;
    private readonly CoordinateMetadataService _coordinateMetadataService;
    private readonly ThumbnailPriorityScheduler _thumbnailScheduler = new();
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
        _sceneMetadataService = new SceneMetadataService(_logger);
        _characterMetadataService = new CharacterMetadataService(_logger);
        _coordinateMetadataService = new CoordinateMetadataService(_logger);
        _pluginService = new PluginService(
            _logger,
            Path.Combine(AppPaths.LocalFolder, AppFiles.PluginsFolder));
        _localSourceRegistry = new LocalSourceRegistry(_logger);
        _dialogService = new DialogService(_logger, () => _mainWindow?.Content?.XamlRoot);
        AppLanguage.ApplyStartup(_settingsService.LoadLanguageSync(), _logger);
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
            config = await _settingsService.LoadConfigAsync();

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

        // The launcher page is the first page: its installs load now, beside the
        // plugins and the view models, rather than after them, so the first frame
        // usually has them already (performance phase 1).
        StartLauncher(config);

        var thumbnailCacheService = _thumbnailCacheService;
        var shutdownToken = AppShutdownToken;
        Task.Run(() =>
        {
            var minAge = ThumbnailCacheService.DefaultOrphanTempMinAge;
            ThumbnailCacheMaintenance.SweepOrphanTempFiles(
                thumbnailCacheService.CacheFolder,
                minAge,
                (ex, file) => _logger.LogError("Startup.SweepCacheTemp", ex, file),
                shutdownToken);
            ThumbnailCacheMaintenance.SweepOrphanTempFiles(
                AppPaths.LocalFolder,
                minAge,
                (ex, file) => _logger.LogError("Startup.SweepLocalTemp", ex, file),
                shutdownToken);
            ThumbnailCacheMaintenance.EnforceSizeLimit(
                thumbnailCacheService.CacheFolder,
                ThumbnailCacheService.DefaultMaxCacheBytes,
                (ex, file) => _logger.LogError("Startup.EvictThumbnailCache", ex, file),
                shutdownToken);
        }, shutdownToken).Observe(_logger, "Startup.CacheMaintenance");

        try
        {
            // The UI language is handed over at load, so a plugin's first
            // request is already in the language the user reads. Manifests are
            // read without loading; a broken plugin is recorded as Failed and
            // must never stop the window from opening.
            await _pluginService.LoadAsync(UiText.Get("Meta_LanguageTag"));
        }
        catch (Exception ex)
        {
            _logger.LogError("Plugins", ex);
        }

        // Before ImportService, which snapshots the capability lists. Built-ins
        // sort after installed plugins regardless of when they register;
        // AuthorInfoService also subscribes to runtime plugin changes.
        _pluginService.RegisterBuiltIn(LocalSourceProvider.OwnerId, new LocalSourceProvider(_localSourceRegistry));
        var capabilities = _pluginService.Capabilities;
        var artworkSources = capabilities.All<IArtworkSource>();
        var authorSources = capabilities.All<IAuthorSource>();

        Task.Run(async () =>
        {
            try
            {
                var updates = await new PluginUpdateChecker(_logger)
                    .CheckUpdatesAsync(
                        _pluginService.Plugins,
                        capabilities.All<IUpdateSource>(),
                        shutdownToken);
                if (!shutdownToken.IsCancellationRequested && updates.Count > 0)
                    _pluginService.ApplyUpdateInfo(updates);
            }
            catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError("PluginUpdateCheck", ex);
            }
        }, shutdownToken).Observe(_logger, "PluginUpdate.BackgroundCheck");

        var dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var authorInfoService = new AuthorInfoService(
            _pluginService,
            dispatcherQueue,
            _logger);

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
            new SceneRatingResolver(_pluginService.Capabilities, _userCardRatings, _logger),
            _logger);
        var characterGalleryViewModel = new CharacterGalleryViewModel(
            _characterCardService,
            _settingsService,
            _thumbnailCacheService,
            _characterMetadataService,
            settingsViewModel,
            _thumbnailScheduler,
            _logger);
        var coordinateGalleryViewModel = new CoordinateGalleryViewModel(
            _coordinateCardService,
            _settingsService,
            _thumbnailCacheService,
            _coordinateMetadataService,
            settingsViewModel,
            _thumbnailScheduler,
            _logger);
        // Shared by the online import page and the local collection page: one
        // library scan between them, and one execution coordinator, which
        // serializes transactions so two of them never move files into the
        // same author folder at once.
        var postMetadataStore = new PostMetadataStore();
        var libraryFileCache = new LibraryFileCache();
        var executionCoordinator = new ImportExecutionCoordinator(
            new ImportTransactionExecutor(postMetadataStore).ExecuteTransactionAsync,
            action => dispatcherQueue.TryEnqueue(() => action()));

        ImportService? importService = null;
        ImportViewModel? importViewModel = null;
        AuthorPostService? authorPostService = null;
        if (artworkSources.Count > 0)
        {
            importService = new ImportService(
                artworkSources,
                authorSources,
                capabilities.All<IReverseImageSearch>().FirstOrDefault(),
                _settingsService.LoadConfigAsync,
                _logger,
                postMetadataStore,
                libraryFileCache);
            importViewModel = new ImportViewModel(
                importService,
                executionCoordinator,
                _settingsService,
                _pluginService.Capabilities,
                dispatcherQueue,
                _logger,
                _activityCenter);

            if (authorSources.Count > 0)
            {
                authorPostService = new AuthorPostService(
                    artworkSources,
                    authorSources,
                    _settingsService,
                    _logger);
            }
        }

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
            importService,
            importViewModel,
            authorPostService);

        ApplyCornerStyle(settingsViewModel.SquareCorners);
        _mainWindow = new MainWindow();
        var launcher = Services.GetRequiredService<LauncherService>();
        var launcherViewModel = Services.GetRequiredService<LauncherViewModel>();
        var usageRecordService = Services.GetRequiredService<UsageRecordService>();
        var cardStates = Services.GetRequiredService<CardStateService>();
        var artworkRefetch = Services.GetService<ArtworkRefetchService>();
        List<ShutdownParticipant> shutdownParticipants =
        [
            new(() => Task.WhenAll(characterGalleryViewModel.StopMetadataAsync(), _characterMetadataService.StopAsync()),
                _characterMetadataService.DisposePersistence),
            new(() => Task.WhenAll(coordinateGalleryViewModel.StopMetadataAsync(), _coordinateMetadataService.StopAsync()),
                _coordinateMetadataService.DisposePersistence),
            new(() => Task.WhenAll(galleryViewModel.StopMetadataAsync(), _sceneMetadataService.StopAsync()),
                _sceneMetadataService.DisposePersistence),
            new(_sceneCardCacheService.StopAsync, _sceneCardCacheService.Dispose),
            new(launcher.StopAsync, () => { launcherViewModel.Dispose(); launcher.Dispose(); }),
            new(usageRecordService.StopAsync, usageRecordService.Dispose),
            new(settingsViewModel.FlushAsync, settingsViewModel.Dispose),
            new(cardStates.StopAsync, cardStates.Dispose)
        ];
        if (artworkRefetch is not null)
            shutdownParticipants.Add(new(artworkRefetch.StopAsync, artworkRefetch.Dispose));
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
                if (!await metadataShutdown.WaitAsync(AppTiming.ShutdownWait))
                    _logger.LogError("App.MetadataShutdownTimeout", new TimeoutException());
            }
            catch (Exception ex) { _logger.LogError("App.MetadataShutdown", ex); }
            try
            {
                // Bounded by its own shared deadline (PluginLifecycle.ShutdownTimeout);
                // plugins that miss it are logged and left running, never awaited further.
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
            _thumbnailScheduler.Dispose();
            _dialogService.Dispose();
            // Normally already done in Closing; same task when it was.
            _pluginService.ShutdownAsync().Observe(_logger, "App.PluginShutdown");
        };
        _mainWindow.Activate();

        _pluginService.SetTextDialog((title, message, placeholder, ct) =>
            ShowInputDialogAsync(dispatcherQueue, title, message, placeholder, ct));

        authorSourceCoordinator.EnsureLoadedAsync().Observe(_logger, "AuthorSource.InitialLoad");
        WarmUpInstalledModsAsync(shutdownToken).Observe(_logger, "Mods.WarmUp");
    }

    /// <summary>
    /// Reads the mods folders once the start-up work has had its turn, so the first card shown
    /// already has an answer instead of "checking". Does nothing with the check turned off.
    /// </summary>
    private async Task WarmUpInstalledModsAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested) return;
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
    /// with the game folders straight from the config (the settings view model that
    /// used to supply them is built only after the plugins have loaded). The launcher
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
            LauncherService.IsAnyGameRunning,
            () => LauncherPlatform.RunsAtLowIntegrity,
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
        ImportService? importService,
        ImportViewModel? importViewModel,
        AuthorPostService? authorPostService)
    {
        Services.Add(_logger);
        Services.Add(_appLifetime);
        Services.Add<IBackgroundActivityCenter>(_activityCenter);
        Services.Add<IDialogService>(_dialogService);
        Services.Add(_settingsService);
        Services.Add(_sceneCardService);
        Services.Add(_characterCardService);
        Services.Add(_coordinateCardService);
        Services.Add(_thumbnailCacheService);
        Services.Add(_thumbnailScheduler);
        Services.Add(_sceneCardCacheService);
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
        Services.Add(new TagCloudService(
            Services.GetRequiredService<LibraryRegistry>(), _pluginService.Capabilities, _logger));
        Services.Add(new TagDictionaryService(_pluginService.Capabilities, _logger));
        Services.Add(_userCardRatings);
        Services.Add(new InstalledModService(_settingsService.LoadConfigAsync, _logger, () => settingsViewModel.ModAnalysisEnabled));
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
        // A rating that could not be recorded leaves an R-18 card reading as G,
        // which nothing on screen would otherwise show; the toast stays until dismissed.
        async Task FileCommittedRatings(IReadOnlyList<string> paths, IEnumerable<Models.ImportItem> items)
        {
            var failed = await cardStates.FileImportedRatingsAsync(paths, items);
            if (failed > 0)
                AppToast.Show(string.Format(UiText.Get("Import_RatingsNotSaved"), failed),
                    InfoBarSeverity.Warning, key: "import-ratings", sticky: true);
        }
        localImportViewModel.FileCommittedRatings = FileCommittedRatings;
        if (importViewModel is not null) importViewModel.Execution.FileCommittedRatings = FileCommittedRatings;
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
        Services.Add(authorsViewModel);
        Services.Add(localImportViewModel);
        Services.Add(authorSourceCoordinator);
        if (importService is not null)
        {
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
        }
        if (importViewModel is not null) Services.Add(importViewModel);
        if (authorPostService is not null)
        {
            Services.Add(authorPostService);
            Services.Add(new ArtworkRefetchService(
                authorPostService,
                DispatcherQueue.GetForCurrentThread(),
                _logger,
                // The tag cloud is read from the sidecars this rewrites.
                () => Services.GetRequiredService<TagCloudService>().BuildAsync()
                    .Observe(_logger, "ArtworkRefetch.RebuildTagCloud"),
                activities: _activityCenter));
        }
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
