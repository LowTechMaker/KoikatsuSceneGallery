using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using Microsoft.UI.Dispatching;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Thin facade coordinating the four import collaborators while preserving the
/// existing DI and test surface:
/// <list type="bullet">
/// <item><see cref="ImportInspectionService"/> classifies cards, parses provenance/filenames, and scans author directories off the UI thread.</item>
/// <item><see cref="ImportRemoteLookupService"/> fetches remote metadata and publishes enriched fields through <see cref="AwaitedUiPublication"/>.</item>
/// <item><see cref="ImportDestinationResolver"/> owns <see cref="ImportResolutionCoordinator{T}"/> to coalesce UI edits and resolve destination paths.</item>
/// <item><see cref="ImportCommitService"/> executes atomic disk commits, sidecar writes, links, and library cache updates, leaving post-commit <see cref="AsyncOperationDrain"/> draining to callers.</item>
/// </list>
/// </summary>
public sealed class ImportService
{
    private readonly ImportInspectionService _inspection;
    private readonly ImportRemoteLookupService _remoteLookup;
    private readonly ImportDestinationResolver _destinationResolver;
    private readonly ImportCommitService _commit;

    public ImportService(
        IReadOnlyList<IArtworkSource> importProviders,
        IReadOnlyList<IAuthorSource> authorProviders,
        IReverseImageSearch? reverseImageSearch,
        SettingsService settingsService,
        IAppLogger logger)
        : this(
            importProviders,
            authorProviders,
            reverseImageSearch,
            settingsService.LoadConfigAsync,
            logger,
            new PostMetadataStore(),
            new LibraryFileCache())
    {
    }

    internal ImportService(
        IReadOnlyList<IArtworkSource> importProviders,
        IReadOnlyList<IAuthorSource> authorProviders,
        IReverseImageSearch? reverseImageSearch,
        Func<Task<SettingsService.ConfigData>> loadConfig,
        IAppLogger logger,
        PostMetadataStore metadataStore,
        LibraryFileCache libraryFileCache)
        : this(
            importProviders,
            authorProviders,
            loadConfig,
            logger,
            metadataStore,
            libraryFileCache,
            () => reverseImageSearch)
    {
    }

    internal ImportService(
        IReadOnlyList<IArtworkSource> importProviders,
        IReadOnlyList<IAuthorSource> authorProviders,
        Func<Task<SettingsService.ConfigData>> loadConfig,
        IAppLogger logger,
        PostMetadataStore metadataStore,
        LibraryFileCache libraryFileCache,
        Func<IReverseImageSearch?>? getReverseImageSearch = null)
    {
        async Task<ImportRoutingConfig> LoadRoutingConfig()
            => ToRoutingConfig(await loadConfig().ConfigureAwait(false));

        var libraryIndexer = new ImportLibraryIndexer(libraryFileCache, logger.LogError);
        _destinationResolver = new ImportDestinationResolver(
            importProviders,
            authorProviders,
            LoadRoutingConfig,
            libraryIndexer,
            logger);
        _inspection = new ImportInspectionService(
            importProviders,
            authorProviders,
            _destinationResolver,
            LoadRoutingConfig,
            logger,
            async (path, token) =>
                await ImageFingerprintService.ComputeAsync(path, token).ConfigureAwait(false) is { } fp
                    ? (fp.PHash, fp.Histogram)
                    : null);
        _remoteLookup = new ImportRemoteLookupService(
            importProviders,
            authorProviders,
            getReverseImageSearch ?? (() => null),
            logger);
        _commit = new ImportCommitService(
            _destinationResolver,
            LoadRoutingConfig,
            metadataStore,
            libraryFileCache,
            logger,
            fileName => UiText.Format("Import_Error_ArtworkConflict", fileName),
            () => UiText.Get("Import_Error_FileExists"));
    }

    /// <summary>The installed reverse image search, or null. Its own settings (API key) stay with the plugin.</summary>
    public IReverseImageSearch? ReverseImageSearch => _remoteLookup.ReverseImageSearch;

    public Task ComputeFingerprintsAsync(IReadOnlyList<ImportItem> items, CancellationToken ct)
        => _inspection.ComputeFingerprintsAsync(items, ct);

    public ArtworkId? ResolveReviewArtworkInput(string input, string? preferredProviderId)
        => _inspection.ResolveReviewArtworkInput(input, preferredProviderId);

    public ArtworkId CreateManualArtworkId(string id)
        => _inspection.CreateManualArtworkId(id);

    /// <summary>The artwork's metadata, or null when it is gone, could not be fetched, or no source handles it.</summary>
    public Task<ArtworkInfo?> FetchArtworkInfoAsync(ArtworkId artworkId, CancellationToken ct)
        => _remoteLookup.FetchArtworkInfoAsync(artworkId, ct);

    public Task<AuthorInfo?> FetchAuthorInfoAsync(AuthorKey authorKey, bool forceRefresh, CancellationToken ct)
        => _remoteLookup.FetchAuthorInfoAsync(authorKey, forceRefresh, ct);

    public Task<ReverseImageSearchResult?> SearchReverseImageAsync(string imagePath, CancellationToken ct)
        => _remoteLookup.SearchReverseImageAsync(imagePath, ct);

    /// <summary>
    /// Analyzes a batch of dropped file paths: classifies card type on a
    /// background thread (keeping the UI responsive), adds valid cards to the
    /// collection as they are found, then fetches artwork metadata and resolves
    /// destination folders.
    /// </summary>
    public Task<int> AnalyzeAsync(
        IReadOnlyList<string> filePaths,
        ObservableCollection<ImportItem> items,
        DispatcherQueue dispatcher,
        CancellationToken ct,
        ImportAnalysisOptions? options = null)
        => AnalyzeAsync(filePaths, items, WrapDispatcher(dispatcher), ct, options, coordinator: null);

    internal Task<int> AnalyzeAsync(
        IReadOnlyList<string> filePaths,
        ObservableCollection<ImportItem> items,
        DispatcherQueue dispatcher,
        CancellationToken ct,
        ImportAnalysisOptions? options,
        ImportResolutionCoordinator<ResolveDiagnosticResult>? coordinator)
        => AnalyzeAsync(filePaths, items, WrapDispatcher(dispatcher), ct, options, coordinator);

    internal async Task<int> AnalyzeAsync(
        IReadOnlyList<string> filePaths,
        ObservableCollection<ImportItem> items,
        Func<Action, bool> enqueue,
        CancellationToken ct,
        ImportAnalysisOptions? options = null,
        ImportResolutionCoordinator<ResolveDiagnosticResult>? coordinator = null)
    {
        var (validItems, rejectedCount) = await _inspection.ClassifyBatchAsync(
            filePaths,
            options ?? ImportAnalysisOptions.Default,
            ct).ConfigureAwait(false);

        await AwaitedUiPublication.InvokeAsync(enqueue, () =>
        {
            ct.ThrowIfCancellationRequested();
            foreach (var item in validItems) items.Add(item);
            return true;
        }, ct).ConfigureAwait(false);

        await _remoteLookup.EnrichAnalyzedItemsAsync(validItems, items, enqueue, ct).ConfigureAwait(false);
        await _destinationResolver.ReResolveWithDetailedDiagnosticsAsync(items, enqueue, ct, coordinator: coordinator).ConfigureAwait(false);

        return rejectedCount;
    }

    /// <summary>
    /// Scans all library roots for author folders, returning deduplicated authors
    /// sorted by name. Used by the manual-assign picker.
    /// </summary>
    public Task<List<(string Name, string Id, string ProviderId)>> GetKnownAuthorsAsync(CancellationToken ct)
        => _inspection.GetKnownAuthorsAsync(ct);

    /// <summary>
    /// Re-resolves destination paths for all ReadyToImport items. Called after
    /// manual author assignment so the newly-assigned items get proper paths.
    /// </summary>
    public async Task ReResolveAsync(
        ObservableCollection<ImportItem> items,
        DispatcherQueue dispatcher,
        CancellationToken ct,
        int? artworkSubfolderThreshold = null,
        bool? useVisualSimilarity = null)
    {
        _ = await ReResolveWithDetailedDiagnosticsAsync(
            items,
            dispatcher,
            ct,
            artworkSubfolderThreshold,
            useVisualSimilarity).ConfigureAwait(false);
    }

    /// <summary>
    /// Re-resolves destinations and reports the background, UI-queue, directory-I/O,
    /// and property-notification costs of the newest pass.
    /// </summary>
    public Task<ResolveDiagnosticResult> ReResolveWithDetailedDiagnosticsAsync(
        ObservableCollection<ImportItem> items,
        DispatcherQueue dispatcher,
        CancellationToken ct,
        int? artworkSubfolderThreshold = null,
        bool? useVisualSimilarity = null,
        bool debounce = false)
        => ReResolveWithDetailedDiagnosticsAsync(
            items,
            WrapDispatcher(dispatcher),
            ct,
            artworkSubfolderThreshold,
            useVisualSimilarity,
            debounce,
            coordinator: null);

    internal Task<ResolveDiagnosticResult> ReResolveWithDetailedDiagnosticsAsync(
        ObservableCollection<ImportItem> items,
        DispatcherQueue dispatcher,
        CancellationToken ct,
        int? artworkSubfolderThreshold,
        bool? useVisualSimilarity,
        bool debounce,
        ImportResolutionCoordinator<ResolveDiagnosticResult>? coordinator)
        => ReResolveWithDetailedDiagnosticsAsync(
            items,
            WrapDispatcher(dispatcher),
            ct,
            artworkSubfolderThreshold,
            useVisualSimilarity,
            debounce,
            coordinator);

    internal Task<ResolveDiagnosticResult> ReResolveWithDetailedDiagnosticsAsync(
        ObservableCollection<ImportItem> items,
        Func<Action, bool> enqueue,
        CancellationToken ct,
        int? artworkSubfolderThreshold = null,
        bool? useVisualSimilarity = null,
        bool debounce = false,
        ImportResolutionCoordinator<ResolveDiagnosticResult>? coordinator = null)
        => _destinationResolver.ReResolveWithDetailedDiagnosticsAsync(
            items,
            enqueue,
            ct,
            artworkSubfolderThreshold,
            useVisualSimilarity,
            debounce,
            coordinator);

    public void CancelPendingResolution()
        => _destinationResolver.CancelPendingResolution();

    /// <summary>
    /// Moves all ReadyToImport (non-excluded) items to their resolved destinations.
    /// </summary>
    public Task ImportAsync(
        ObservableCollection<ImportItem> items,
        DispatcherQueue dispatcher,
        CancellationToken ct)
        => _commit.ImportAsync(items, WrapDispatcher(dispatcher), ct);

    /// <summary>
    /// Puts a link at <paramref name="destination"/> to the library's own copy of the card,
    /// binds the name to the post as an import would, and deletes the source as a consumed
    /// duplicate. Returns why it failed, or null.
    /// </summary>
    internal Task<string?> LinkToExistingAsync(ImportItem item, string destination, string existing, bool symbolic)
        => _commit.LinkToExistingAsync(item, destination, existing, symbolic);

    public void RegisterCommittedLibraryFiles(IEnumerable<string> destinationPaths)
        => _commit.RegisterCommittedLibraryFiles(destinationPaths);

    /// <summary>
    /// Causes the following resolution to rebuild its filename index from disk.
    /// </summary>
    public void InvalidateLibraryFileCache()
        => _commit.InvalidateLibraryFileCache();

    /// <summary>
    /// A question the import page can ask of the library: is there a file of this name,
    /// and of this size when one is given? The first call scans the library.
    /// </summary>
    public Task<Func<string, long?, bool>> GetLibraryLookupAsync(CancellationToken ct)
        => _commit.GetLibraryLookupAsync(ct);

    internal Task<string?> ResolveLibraryCardDestinationAsync(ImportItem item, CancellationToken ct)
        => _destinationResolver.ResolveLibraryCardDestinationAsync(item, ct);

    internal Task WriteLibraryCardSidecarAsync(ImportItem item, CancellationToken cancellationToken)
        => _commit.WriteLibraryCardSidecarAsync(item, cancellationToken);

    internal Task<LayoutMigrationOptions> BuildLayoutMigrationOptionsAsync()
        => _destinationResolver.BuildLayoutMigrationOptionsAsync();

    private static Func<Action, bool> WrapDispatcher(DispatcherQueue dispatcher)
        => action => dispatcher.TryEnqueue(() => action());

    private static ImportRoutingConfig ToRoutingConfig(SettingsService.ConfigData config) => new(
        config.FolderPaths,
        config.CharacterFolderPaths,
        config.CoordinateFolderPaths,
        config.ImportSubfolder,
        config.AuthorFolderFormat,
        config.ArtworkFolderFormat,
        config.UnknownFolderName,
        config.KoikatsuFolderName,
        config.KoikatsuSunshineFolderName,
        config.GFolderName,
        config.R18FolderName,
        config.R18GFolderName,
        config.ArtworkSubfolderThreshold,
        config.UseVisualSimilarity);
}
