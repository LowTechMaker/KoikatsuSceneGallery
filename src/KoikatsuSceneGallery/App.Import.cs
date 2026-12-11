using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.Services.Plugins;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery;

public partial class App
{
    private sealed record ImportModule(
        ImportService ImportService,
        LocalImportViewModel LocalImportViewModel,
        ImportExecutionCoordinator ExecutionCoordinator);

    private ImportModule AssembleImportModule(
        LibraryModule library,
        LiveCapabilityList<IArtworkSource> artworkSources,
        LiveCapabilityList<IAuthorSource> authorSources,
        LiveCapabilityList<IReverseImageSearch> reverseImageSearchSources,
        DispatcherQueue dispatcherQueue)
    {
        // Shared by the online import page and the local collection page: one
        // library scan between them, and one execution coordinator, which
        // serializes transactions so two of them never move files into the
        // same author folder at once.
        var postMetadataStore = new PostMetadataStore();
        // An import (or an unbind) changed a sidecar: the parsed copies the rating
        // resolver and the tag cloud share are out of date. Both live as long as the app.
        postMetadataStore.SidecarsChanged += _ => library.PostSidecarCache.Invalidate();
        var libraryFileCache = new LibraryFileCache();
        var executionCoordinator = new ImportExecutionCoordinator(
            new ImportTransactionExecutor(postMetadataStore).ExecuteTransactionAsync,
            action => dispatcherQueue.TryEnqueue(() => action()));

        // One shared ImportService for both local and online import: each page
        // owns its own ImportResolutionCoordinator so overlapping destination
        // resolutions never cancel each other, while LiveCapabilityList sees
        // plugins once they finish loading.
        var importService = new ImportService(
            artworkSources,
            authorSources,
            _settingsService.LoadConfigAsync,
            _logger,
            postMetadataStore,
            libraryFileCache,
            () => reverseImageSearchSources.FirstOrDefault());
        var localImportViewModel = new LocalImportViewModel(
            importService,
            executionCoordinator,
            _localSourceRegistry,
            library.AuthorInfoService,
            _thumbnailCacheService,
            dispatcherQueue,
            _logger,
            _activityCenter);
        localImportViewModel.FileCommittedRatings = (paths, items) =>
            FileCommittedRatingsAsync(library.CardStates, paths, items);

        Services.Add(importService);
        Services.Add(localImportViewModel);

        return new ImportModule(importService, localImportViewModel, executionCoordinator);
    }

    /// <summary>
    /// The services that exist only with an online import plugin: as before, decided by
    /// whether any plugin offers artwork, only now after the plugins have loaded.
    /// </summary>
    private void AddPluginServices(
        SettingsViewModel settingsViewModel,
        CardStateService cardStates,
        ImportService importService,
        LocalImportViewModel localImportViewModel,
        ImportExecutionCoordinator executionCoordinator,
        DispatcherQueue dispatcherQueue)
    {
        var capabilities = _pluginService.Capabilities;
        var artworkSources = capabilities.All<IArtworkSource>();
        if (artworkSources.Count == 0) return;
        var authorSources = capabilities.All<IAuthorSource>();

        var importViewModel = new ImportViewModel(
            importService,
            executionCoordinator,
            _settingsService,
            capabilities,
            dispatcherQueue,
            _logger,
            _activityCenter,
            getInstalledModService: () => Services.GetService<InstalledModService>());
        importViewModel.Execution.FileCommittedRatings = (paths, items) => FileCommittedRatingsAsync(cardStates, paths, items);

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
}
