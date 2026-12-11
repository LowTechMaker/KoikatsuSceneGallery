using System.Collections.ObjectModel;
using System.Diagnostics;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

internal sealed record ImportRoutingConfig(
    IReadOnlyList<string> FolderPaths,
    IReadOnlyList<string> CharacterFolderPaths,
    IReadOnlyList<string> CoordinateFolderPaths,
    string ImportSubfolder,
    string AuthorFolderFormat,
    string ArtworkFolderFormat,
    string UnknownFolderName,
    string KoikatsuFolderName,
    string KoikatsuSunshineFolderName,
    string GFolderName,
    string R18FolderName,
    string R18GFolderName,
    int ArtworkSubfolderThreshold,
    bool UseVisualSimilarity);

/// <summary>
/// Resolves target author, game, rating, and artwork folder paths for import items.
/// Owns <see cref="ImportResolutionCoordinator{T}"/> and pairs it with
/// <see cref="AwaitedUiPublication"/> so overlapping UI edits coalesce, stale
/// background library-index scans are canceled, and resolved destinations are
/// committed only while the pass version remains current.
/// </summary>
internal sealed class ImportDestinationResolver(
    IReadOnlyList<IArtworkSource> importProviders,
    IReadOnlyList<IAuthorSource> authorProviders,
    Func<Task<ImportRoutingConfig>> loadConfig,
    ImportLibraryIndexer libraryIndexer,
    IAppLogger logger,
    ImportResolutionCoordinator<ResolveDiagnosticResult>? resolutionCoordinator = null)
{
    /// <summary>How long a resolution pass may take before it is worth recording.</summary>
    private static readonly int SlowResolutionMs = (int)AppTiming.SlowResolution.TotalMilliseconds;

    private readonly ImportResolutionCoordinator<ResolveDiagnosticResult> _resolution =
        resolutionCoordinator ?? new ImportResolutionCoordinator<ResolveDiagnosticResult>();

    internal IArtworkSource? FindProvider(string providerId)
        => importProviders.FirstOrDefault(p => p.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase));

    // Capabilities are registered separately in SDK 2.0, so there is no
    // "the import provider is also an author provider" fallback any more.
    internal IAuthorSource? FindAuthorProvider(string providerId)
        => authorProviders.FirstOrDefault(p => p.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase));

    internal (string Folder, bool UsesRatingFolders) GetProviderScope(string providerId)
    {
        // Every artwork source declares its destination (SDK 2.0); an id with
        // no installed source keeps the old fallback of its own name.
        if (FindProvider(providerId) is { } provider)
            return (PathSanitizer.SanitizeRelativePath(provider.Destination.FolderName), provider.Destination.UsesRatingFolders);
        return (PathSanitizer.SanitizeRelativePath(providerId), true);
    }

    /// <summary>
    /// The rating folders an author folder can sit under, for finding existing
    /// folders. "" is the three-level layout, where authors sit directly under
    /// the provider (or game) folder. Distinct, so a rating folder name left
    /// blank in the settings does not scan the same folder twice.
    /// </summary>
    internal static string[] GetRatingFolderNames(ImportRoutingConfig config) =>
        [.. new[] { config.GFolderName, config.R18FolderName, config.R18GFolderName, "" }
            .Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];

    internal static string[] GetGameVersionFolderNames(ImportRoutingConfig config) =>
        [config.KoikatsuFolderName, config.KoikatsuSunshineFolderName, ""];

    private static string GetRatingFolder(ContentRating rating, ImportRoutingConfig config) => rating switch
    {
        ContentRating.R18 => config.R18FolderName,
        ContentRating.R18G => config.R18GFolderName,
        _ => config.GFolderName,
    };

    private static string GetGameVersionFolder(GameVersion gameVersion, ImportRoutingConfig config) => gameVersion switch
    {
        GameVersion.Koikatsu => config.KoikatsuFolderName,
        GameVersion.KoikatsuSunshine => config.KoikatsuSunshineFolderName,
        _ => "",
    };

    private static ImportPathOptions GetPathOptions(ImportRoutingConfig config)
        => new(config.ImportSubfolder, config.AuthorFolderFormat, config.ArtworkFolderFormat);

    private static string FormatAuthorFolder(ImportRoutingConfig config, string authorName, string authorId)
        => ImportDestinationPolicy.FormatAuthorFolder(GetPathOptions(config), authorName, authorId);

    private static string FormatArtworkFolder(ImportRoutingConfig config, string? title, string artworkId)
        => ImportDestinationPolicy.FormatArtworkFolder(GetPathOptions(config), title, artworkId);

    private static List<string> GetRootsForCardType(CardType cardType, ImportRoutingConfig config) =>
        [.. ImportDestinationPolicy.SelectRoots(
            cardType,
            config.FolderPaths,
            config.CharacterFolderPaths,
            config.CoordinateFolderPaths)];

    internal static bool IsArtworkFolderImport(ImportItem item)
        => item.ArtworkId is not null
            && item.AuthorDirectoryPath is not null
            && item.DestinationPath is not null
            && !Path.GetDirectoryName(item.DestinationPath)!.Equals(
                item.AuthorDirectoryPath,
                PathComparison.Comparison);

    internal static string BuildArtworkGroupKey(string authorDirectory, ArtworkId artworkId)
        => $"{Path.GetFullPath(authorDirectory)}\u001F{BuildArtworkIdentityKey(artworkId)}";

    internal static string BuildArtworkIdentityKey(ArtworkId artworkId)
        => $"{artworkId.ProviderId}\u001F{artworkId.Id}";

    /// <summary>
    /// Re-resolves destinations and reports the background, UI-queue, directory-I/O,
    /// and property-notification costs of the newest pass.
    /// </summary>
    public Task<ResolveDiagnosticResult> ReResolveWithDetailedDiagnosticsAsync(
        ObservableCollection<ImportItem> items,
        Func<Action, bool> enqueue,
        CancellationToken ct,
        int? artworkSubfolderThreshold = null,
        bool? useVisualSimilarity = null,
        bool debounce = false,
        ImportResolutionCoordinator<ResolveDiagnosticResult>? coordinator = null)
        => (coordinator ?? _resolution).RequestAsync(async token =>
        {
            var snapshot = await AwaitedUiPublication.InvokeAsync(enqueue, () =>
            {
                var capturedItems = items.ToArray();
                var sources = capturedItems.Select(item =>
                    new ImportLibrarySource(item.SourceFilePath, item.FileName)).ToArray();
                return (Items: capturedItems, Sources: sources);
            }, token).ConfigureAwait(false);
            var config = await loadConfig().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var backgroundStopwatch = Stopwatch.StartNew();
            var libraryIndex = await libraryIndexer.BuildAsync(CreateLibraryIndexRequest(config, snapshot.Sources), token).ConfigureAwait(false);
            backgroundStopwatch.Stop();
            var threshold = artworkSubfolderThreshold ?? config.ArtworkSubfolderThreshold;
            var visual = useVisualSimilarity ?? config.UseVisualSimilarity;
            var queueStopwatch = Stopwatch.StartNew();
            return () =>
            {
                queueStopwatch.Stop();
                var diagnostics = new ResolveDiagnosticCollector();
                // Never apply an old snapshot's index to newly added or removed items.
                var current = new ObservableCollection<ImportItem>(snapshot.Items.Where(items.Contains));
                ResolveDestinations(current, config, libraryIndex.IdenticalSourcePaths,
                    libraryIndex.FolderIndex, threshold, visual, diagnostics, libraryIndex.ExistingLibraryPaths);
                var result = diagnostics.ToResult(backgroundStopwatch.ElapsedMilliseconds,
                    queueStopwatch.ElapsedMilliseconds, libraryIndex);
                RecordSlowResolution(result, snapshot.Sources.Length);
                return result;
            };
        }, enqueue, debounce, ct);

    public void CancelPendingResolution() => _resolution.CancelAll();

    /// <summary>
    /// Where the import rules put <paramref name="item"/>, artwork subfolder
    /// included, for a card that is already in the library: the same path an
    /// import would choose, without the "already in library" and duplicate
    /// classification, which would otherwise mark the card as its own copy.
    /// </summary>
    public async Task<string?> ResolveLibraryCardDestinationAsync(ImportItem item, CancellationToken ct)
    {
        var config = await loadConfig().ConfigureAwait(false);
        var libraryIndex = await libraryIndexer.BuildAsync(CreateLibraryIndexRequest(config, []), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        item.Status = ImportItemStatus.ReadyToImport;
        item.DestinationPath = null;
        item.AuthorDirectoryPath = null;
        var providerScopes = importProviders.Select(p => GetProviderScope(p.ProviderId)).ToArray();
        ResolveItemDestination(item, config, libraryIndex.FolderIndex, providerScopes, null);
        if (item.DestinationPath is null) return null;
        // A batch of one: the artwork folder is used when it already exists
        // or when the post's other files in the author folder pass the threshold.
        ResolveArtworkDestinations([item], config, config.ArtworkSubfolderThreshold, useVisualSimilarity: false);
        return item.DestinationPath;
    }

    /// <summary>
    /// What the library layout migration needs, from the same sources the
    /// folder index uses.
    /// </summary>
    public async Task<LayoutMigrationOptions> BuildLayoutMigrationOptionsAsync()
    {
        var config = await loadConfig().ConfigureAwait(false);
        var roots = config.FolderPaths.Concat(config.CharacterFolderPaths).Concat(config.CoordinateFolderPaths)
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var scopes = importProviders
            .Select(provider => (GetProviderScope(provider.ProviderId).Folder, Author: FindAuthorProvider(provider.ProviderId)))
            .Where(scope => scope.Folder.Length > 0)
            .ToList();
        string[] providerFolders = [.. scopes.Select(scope => scope.Folder)
            .Append(config.UnknownFolderName.Trim())
            .Where(folder => folder.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        (string, int)[] ratings = [.. new[]
            {
                (config.GFolderName, SceneRating.General),
                (config.R18FolderName, SceneRating.R18),
                (config.R18GFolderName, SceneRating.R18G),
            }
            .Select(r => (r.Item1.Trim(), r.Item2))
            .Where(r => r.Item1.Length > 0)];
        return new LayoutMigrationOptions(
            roots,
            config.ImportSubfolder.Trim(),
            providerFolders,
            config.UnknownFolderName.Trim(),
            [.. GetGameVersionFolderNames(config).Where(name => !string.IsNullOrWhiteSpace(name))],
            ratings,
            (folder, name) => scopes
                .Where(scope => string.Equals(scope.Folder, folder, StringComparison.OrdinalIgnoreCase))
                .Select(scope => scope.Author?.TryParseFolderName(name)?.Key.Id)
                .FirstOrDefault(id => id is not null));
    }

    internal string? FindArtworkDirectory(string authorDirectory, ArtworkId artworkId)
    {
        if (!Directory.Exists(authorDirectory))
            return null;

        var provider = FindProvider(artworkId.ProviderId);
        if (provider is null)
            return null;

        var candidates = Directory.EnumerateDirectories(authorDirectory)
            .Where(path => !Path.GetFileName(path).Equals(
                PostMetadataStore.MetadataDirectoryName,
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
        return ArtworkDirectoryLookup.FindFirst(candidates, artworkId.ProviderId, artworkId.Id,
            name =>
            {
                var parsed = provider.TryParseFolderName(name);
                return parsed is null ? null : (parsed.ProviderId, parsed.Id);
            });
    }

    internal List<string> FindRootArtworkFiles(
        string authorDirectory,
        ArtworkId artworkId,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(authorDirectory))
            return [];

        var provider = FindProvider(artworkId.ProviderId);
        if (provider is null)
            return [];

        var result = new List<string>();
        foreach (var path in Directory.EnumerateFiles(
                     authorDirectory,
                     "*.png",
                     SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = provider.TryParseFilename(Path.GetFileName(path));
            if (parsed is not null
                && parsed.ProviderId.Equals(artworkId.ProviderId, StringComparison.OrdinalIgnoreCase)
                && parsed.Id.Equals(artworkId.Id, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(path);
            }
        }

        return result;
    }

    private void ResolveDestinations(
        ObservableCollection<ImportItem> items,
        ImportRoutingConfig config,
        IReadOnlySet<string> identicalSourcePaths,
        Dictionary<string, Dictionary<string, string>> folderIndex,
        int artworkThreshold = 1,
        bool useVisualSimilarity = false,
        ResolveDiagnosticCollector? diagnostics = null,
        IReadOnlyDictionary<string, string>? existingLibraryPaths = null)
    {
        var providerScopes = importProviders.Select(p => GetProviderScope(p.ProviderId)).ToArray();

        foreach (var item in items)
        {
            if (item.Status != ImportItemStatus.ReadyToImport || item.CardType == CardType.NotACard)
                continue;

            SetAuthorDirectoryPath(item, null, diagnostics);
            if (identicalSourcePaths.Contains(item.SourceFilePath))
            {
                SetStatus(item, ImportItemStatus.AlreadyInLibrary, diagnostics);
                item.ExistingLibraryPath = existingLibraryPaths?.GetValueOrDefault(item.SourceFilePath);
            }

            ResolveItemDestination(item, config, folderIndex, providerScopes, diagnostics);
        }

        ResolveArtworkDestinations(items, config, artworkThreshold, useVisualSimilarity, diagnostics);
    }

    private void ResolveItemDestination(
        ImportItem item,
        ImportRoutingConfig config,
        Dictionary<string, Dictionary<string, string>> folderIndex,
        IReadOnlyList<(string Folder, bool UsesRatingFolders)> providerScopes,
        ResolveDiagnosticCollector? diagnostics)
    {
        var providerId = item.ArtworkId?.ProviderId ?? item.AuthorProviderId;
        var target = ImportDestinationPolicy.ResolveTarget(new ImportTargetInput(
            Roots: GetRootsForCardType(item.CardType, config),
            ImportSubfolder: config.ImportSubfolder,
            UnknownFolderName: config.UnknownFolderName,
            GameVersionFolder: GetGameVersionFolder(item.GameVersion, config),
            GameVersionFolderNames: GetGameVersionFolderNames(config),
            Scope: providerId is not null ? GetProviderScope(providerId) : (Folder: "", UsesRatingFolders: true),
            RatingFolder: GetRatingFolder(item.Rating, config),
            ProviderScopes: providerScopes,
            HasArtwork: item.ArtworkId is not null,
            ProviderId: providerId,
            AuthorId: item.AuthorId,
            AuthorName: item.AuthorName,
            AuthorProviderId: item.AuthorProviderId,
            FormatAuthorFolder: (name, id) => FormatAuthorFolder(config, name, id)), folderIndex);
        if (target is null) return;

        SetAuthorDirectoryPath(item, target.AuthorDirectory, diagnostics);
        SetDestinationPath(item, Path.Combine(target.Folder, item.FileName), diagnostics);
    }

    private void ResolveArtworkDestinations(
        IReadOnlyList<ImportItem> items,
        ImportRoutingConfig config,
        int artworkThreshold,
        bool useVisualSimilarity,
        ResolveDiagnosticCollector? diagnostics = null)
    {
        var artworkGroups = items
            .Where(item => item.Status == ImportItemStatus.ReadyToImport
                && item.ArtworkId is not null
                && item.AuthorDirectoryPath is not null
                && item.DestinationPath is not null)
            .GroupBy(
                item => BuildArtworkGroupKey(
                    item.AuthorDirectoryPath!,
                    item.ArtworkId!),
                StringComparer.OrdinalIgnoreCase);

        foreach (var group in artworkGroups)
        {
            var artworkItems = group.ToList();
            var first = artworkItems[0];
            var authorDirectory = first.AuthorDirectoryPath!;
            var artworkId = first.ArtworkId!;

            try
            {
                var existingArtworkDirectory = MeasureArtworkDirectoryLookup(
                    diagnostics,
                    () => FindArtworkDirectory(authorDirectory, artworkId));
                var existingRootFiles = MeasureArtworkDirectoryLookup(
                    diagnostics,
                    () => FindRootArtworkFiles(
                        authorDirectory,
                        artworkId,
                        CancellationToken.None));

                bool shouldUseArtworkDirectory;
                if (existingArtworkDirectory is not null)
                {
                    shouldUseArtworkDirectory = true;
                }
                else if (existingRootFiles.Count > 0)
                {
                    shouldUseArtworkDirectory = ImportDestinationPolicy.ShouldCreateArtworkFolder(
                        alreadyExists: false,
                        artworkThreshold,
                        existingRootFiles.Count + artworkItems.Count,
                        visualSimilarityVerdict: null);
                }
                else
                {
                    var visualVerdict = useVisualSimilarity
                        ? CardGroupingService.ShouldGroupAsArtwork(artworkItems)
                        : null;
                    shouldUseArtworkDirectory = ImportDestinationPolicy.ShouldCreateArtworkFolder(
                        alreadyExists: false,
                        artworkThreshold,
                        artworkItems.Count,
                        visualVerdict);
                }

                if (!shouldUseArtworkDirectory)
                    continue;

                var artworkDirectory = existingArtworkDirectory
                    ?? Path.Combine(
                        authorDirectory,
                        FormatArtworkFolder(config, first.Title, artworkId.Id));
                foreach (var item in artworkItems)
                    SetDestinationPath(item, Path.Combine(artworkDirectory, item.FileName), diagnostics);
            }
            catch (Exception ex)
            {
                logger.LogError("Import.ResolveArtworkDirectory", ex, authorDirectory);
            }
        }
    }

    private ImportLibraryIndexRequest CreateLibraryIndexRequest(
        ImportRoutingConfig config,
        IReadOnlyList<ImportLibrarySource> sources)
    {
        var roots = config.FolderPaths.Concat(config.CharacterFolderPaths)
            .Concat(config.CoordinateFolderPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var scopes = importProviders.Select(provider =>
        {
            var scope = GetProviderScope(provider.ProviderId);
            var authorProvider = FindAuthorProvider(provider.ProviderId);
            return new ImportLibraryProviderScope(scope.Folder,
                scope.UsesRatingFolders ? GetRatingFolderNames(config) : [""],
                name => authorProvider?.TryParseFolderName(name)?.Key.Id);
        }).ToArray();
        return new(sources, roots, config.ImportSubfolder, GetGameVersionFolderNames(config), scopes);
    }

    private void RecordSlowResolution(ResolveDiagnosticResult result, int sourceCount)
    {
        var rebuiltIndex = result.BgLibraryScanAndCandidateIndexElapsedMs > 0;
        var total = result.BackgroundIndexElapsedMs + result.UiQueueDelayMs
            + result.UiArtworkDirectoryLookupElapsedMs + result.UiPropertyAssignmentElapsedMs;
        if (!rebuiltIndex && total < SlowResolutionMs)
            return;

        var message =
                $"cards={sourceCount} total={total}ms background={result.BackgroundIndexElapsedMs}ms "
                + $"libraryScan={result.BgLibraryScanAndCandidateIndexElapsedMs}ms"
                + $"{(rebuiltIndex ? " (rebuilt)" : "")} "
                + $"byteCompare={result.BgByteComparisonElapsedMs}ms "
                + $"folderIndex={result.BgFolderIndexElapsedMs}ms "
                + $"uiQueue={result.UiQueueDelayMs}ms "
                + $"artworkLookup={result.UiArtworkDirectoryLookupElapsedMs}ms "
                + $"assign={result.UiPropertyAssignmentElapsedMs}ms "
                + $"compared={result.TotalCandidatesCompared} "
                + $"duplicates={result.ActualIdenticalDuplicates} "
                + $"mismatches={result.ActualContentMismatches}";

        _ = Task.Run(() => logger.LogError("Import.SlowResolution", new TimeoutException(message)));
    }

    private static T MeasureArtworkDirectoryLookup<T>(
        ResolveDiagnosticCollector? diagnostics,
        Func<T> operation)
        => diagnostics is null
            ? operation()
            : diagnostics.MeasureArtworkDirectoryLookup(operation);

    private static void SetAuthorDirectoryPath(
        ImportItem item,
        string? value,
        ResolveDiagnosticCollector? diagnostics)
    {
        if (string.Equals(item.AuthorDirectoryPath, value, StringComparison.Ordinal))
            return;

        if (diagnostics is null)
        {
            item.AuthorDirectoryPath = value;
            return;
        }

        diagnostics.MeasurePropertyAssignment(() => item.AuthorDirectoryPath = value);
    }

    private static void SetDestinationPath(
        ImportItem item,
        string? value,
        ResolveDiagnosticCollector? diagnostics)
    {
        if (string.Equals(item.DestinationPath, value, StringComparison.Ordinal))
            return;

        if (diagnostics is null)
        {
            item.DestinationPath = value;
            return;
        }

        diagnostics.MeasurePropertyAssignment(() => item.DestinationPath = value);
        diagnostics.DestinationPathAssignments++;
    }

    private static void SetStatus(
        ImportItem item,
        ImportItemStatus value,
        ResolveDiagnosticCollector? diagnostics)
    {
        if (item.Status == value)
            return;

        if (diagnostics is null)
        {
            item.Status = value;
            return;
        }

        diagnostics.MeasurePropertyAssignment(() => item.Status = value);
        if (value == ImportItemStatus.AlreadyInLibrary)
            diagnostics.StatusTransitionsToAlreadyInLibrary++;
    }
}
