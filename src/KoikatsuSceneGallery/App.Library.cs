using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;

namespace KoikatsuSceneGallery;

public partial class App
{
    private readonly UserCardRatingStore _userCardRatings = new();
    private readonly SceneCardService _sceneCardService = new();
    private readonly CharacterAnnotationStore _characterAnnotations = new();
    private CharacterCardService _characterCardService = null!;
    private readonly CoordinateCardService _coordinateCardService = new();
    private SceneCardCacheService _sceneCardCacheService = null!;
    private CharacterCardCacheService _characterCardCacheService = null!;
    private CoordinateCardCacheService _coordinateCardCacheService = null!;
    private SceneMetadataService _sceneMetadataService = null!;
    private CharacterMetadataService _characterMetadataService = null!;
    private CoordinateMetadataService _coordinateMetadataService = null!;
    private LocalSourceRegistry _localSourceRegistry = null!;

    private sealed record LibraryModule(
        SettingsViewModel SettingsViewModel,
        GalleryViewModel GalleryViewModel,
        CharacterGalleryViewModel CharacterGalleryViewModel,
        CoordinateGalleryViewModel CoordinateGalleryViewModel,
        AuthorInfoService AuthorInfoService,
        AuthorsViewModel AuthorsViewModel,
        AuthorSourceCoordinator AuthorSourceCoordinator,
        PostSidecarCache PostSidecarCache,
        ThumbnailBitmapCache ThumbnailBitmapCache,
        LibraryRegistry LibraryRegistry,
        CardStateService CardStates,
        UsageRecordService UsageRecordService);

    private void InitializeLibraryServices()
    {
        _characterCardService = new CharacterCardService(_characterAnnotations);
        _sceneCardCacheService = new SceneCardCacheService(_logger);
        _characterCardCacheService = new CharacterCardCacheService(_logger);
        _coordinateCardCacheService = new CoordinateCardCacheService(_logger);
        _sceneMetadataService = new SceneMetadataService(_logger);
        _characterMetadataService = new CharacterMetadataService(_logger);
        _coordinateMetadataService = new CoordinateMetadataService(_logger);
        _localSourceRegistry = new LocalSourceRegistry(_logger);
    }

    private LibraryModule AssembleLibraryModule(
        SettingsService.ConfigData? config,
        DispatcherQueue dispatcherQueue,
        CancellationToken shutdownToken)
    {
        var capabilities = _pluginService.Capabilities;
        var thumbnailBitmapCache = new ThumbnailBitmapCache(
            _thumbnailCacheService, _logger, dispatcherQueue, shutdownToken: shutdownToken);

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
            _logger,
            getInstalledModService: () => Services.GetService<InstalledModService>());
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
                capabilities, _userCardRatings, _logger, postSidecarCache, shutdownToken),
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
            _thumbnailProbeScheduler,
            _characterAnnotations);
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

        Services.Add(_sceneCardService);
        Services.Add(_characterCardService);
        Services.Add(_coordinateCardService);
        Services.Add(thumbnailBitmapCache);
        Services.Add(_sceneCardCacheService);
        Services.Add(_characterCardCacheService);
        Services.Add(_coordinateCardCacheService);
        Services.Add(_sceneMetadataService);
        Services.Add(_characterMetadataService);
        Services.Add(_characterAnnotations);
        Services.Add(_coordinateMetadataService);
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
        Services.Add(new TagCloudService(libraryRegistry, capabilities, _logger, postSidecarCache));
        Services.Add(new TagDictionaryService(capabilities, _logger));
        Services.Add(_userCardRatings);

        var cardStates = new CardStateService(new CardStateStore(), settingsViewModel, _logger);
        Services.Add(cardStates);
        // The galleries hide "not for me" cards themselves; they only need to
        // be told which those are and when that changed.
        foreach (var library in libraryRegistry.All)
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
        cardStates.StateChanged += galleryViewModel.RefreshFiledRatings;
        LoadInitialCardStatesAsync(cardStates, libraryRegistry, galleryViewModel, shutdownToken)
            .Observe(_logger, "CardState.InitialLoad");

        var usageRecordService = new UsageRecordService(settingsViewModel, _logger);
        Services.Add(usageRecordService);
        // Titles and tags come from the sidecars the scene ratings already read;
        // author counts from the author index. Neither reads a file per tile.
        // The gallery also brings the app-wide rating filter and the rule it applies.
        Services.Add(new HomeViewModel(libraryRegistry, cardStates,
            galleryViewModel.RatingResolver, authorInfoService, galleryViewModel, usageRecordService));
        Services.Add(authorsViewModel);
        Services.Add(authorSourceCoordinator);

        return new LibraryModule(
            settingsViewModel,
            galleryViewModel,
            characterGalleryViewModel,
            coordinateGalleryViewModel,
            authorInfoService,
            authorsViewModel,
            authorSourceCoordinator,
            postSidecarCache,
            thumbnailBitmapCache,
            libraryRegistry,
            cardStates,
            usageRecordService);
    }

    private StudioCompanionService RegisterStudioCompanion(
        LibraryModule library,
        LauncherService launcher,
        DispatcherQueue dispatcherQueue)
    {
        // The CharaStudio plugin's index and inbox in each game install (SceneGallery-InGamePicker).
        // Started once the window is up (OnLaunchedAsync); stopped with the other services.
        var studioCompanion = new StudioCompanionService(
            library.GalleryViewModel,
            library.CharacterGalleryViewModel,
            library.CoordinateGalleryViewModel,
            library.CardStates,
            _userCardRatings,
            launcher,
            library.SettingsViewModel,
            _thumbnailCacheService,
            library.UsageRecordService,
            _activityCenter,
            dispatcherQueue,
            _logger,
            library.PostSidecarCache,
            _pluginService.Capabilities);
        Services.Add(studioCompanion);
        return studioCompanion;
    }

    private static async Task LoadInitialCardStatesAsync(
        CardStateService cardStates,
        LibraryRegistry libraryRegistry,
        GalleryViewModel galleryViewModel,
        CancellationToken ct)
    {
        await cardStates.EnsureLoadedAsync();
        if (ct.IsCancellationRequested) return;

        foreach (var library in libraryRegistry.All)
            library.ViewModel.RefreshHiddenCards();
        galleryViewModel.RefreshFiledRatings();
    }

    private void DisposeLibraryServices(LibraryModule library)
    {
        _sceneCardService.Dispose();
        _characterCardService.Dispose();
        _coordinateCardService.Dispose();
        library.AuthorInfoService.Dispose();
        library.ThumbnailBitmapCache.Dispose();
    }
}
