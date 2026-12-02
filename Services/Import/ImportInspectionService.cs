using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Performs local card classification, provenance/filename parsing, image
/// fingerprinting, and known-author folder scanning on background threads.
/// Runs prior to <see cref="AwaitedUiPublication"/> batch publication and
/// <see cref="ImportResolutionCoordinator{T}"/> path resolution, honoring
/// caller cancellation without owning long-lived mutable state.
/// </summary>
internal sealed class ImportInspectionService(
    IReadOnlyList<IArtworkSource> importProviders,
    IReadOnlyList<IAuthorSource> authorProviders,
    ImportDestinationResolver destinationResolver,
    Func<Task<ImportRoutingConfig>> loadConfig,
    IAppLogger logger,
    Func<string, CancellationToken, Task<(ulong PHash, float[] Histogram)?>>? computeFingerprint = null,
    FeedHandoffManifest? feedHandoff = null)
{
    private readonly FeedHandoffManifest _feedHandoff = feedHandoff ?? new FeedHandoffManifest();

    /// <summary>
    /// Classifies a batch of file paths on a background thread so the UI stays
    /// responsive while <see cref="CardTypeClassifier"/> inspects file headers.
    /// </summary>
    public Task<(List<ImportItem> ValidItems, int RejectedCount)> ClassifyBatchAsync(
        IReadOnlyList<string> filePaths,
        ImportAnalysisOptions options,
        CancellationToken ct)
        => Task.Run(() =>
        {
            var valid = new List<ImportItem>(filePaths.Count);
            var rejected = 0;
            foreach (var path in filePaths)
            {
                ct.ThrowIfCancellationRequested();
                var (cardType, gameVersion) = CardTypeClassifier.ClassifyExtended(path);
                if (cardType == CardType.NotACard)
                {
                    rejected++;
                    continue;
                }

                var item = new ImportItem { SourceFilePath = path, Status = ImportItemStatus.Analyzing };
                item.CardType = cardType;
                item.GameVersion = gameVersion;
                if (options.LocalSource is { } localSource)
                {
                    // No file-name parsing for a local batch. A privately
                    // shared name can contain a digit run that would be read
                    // as a remote artwork and fetched in phase 2.
                    item.AuthorProviderId = LocalSourceIdentity.ProviderId;
                    item.AuthorId = localSource.AuthorId;
                    item.AuthorName = localSource.AuthorName;
                }
                else
                {
                    // Feed's byte-hash provenance is stronger than a filename heuristic. This matters for archive
                    // entries whose arbitrary names can look like another provider's artwork id.
                    if (!TryApplyFeedHandoff(item))
                        item.ArtworkId = TryParseFilenameAll(item.FileName);
                }

                valid.Add(item);
            }
            return (valid, rejected);
        }, ct);

    public async Task ComputeFingerprintsAsync(IReadOnlyList<ImportItem> items, CancellationToken ct)
    {
        if (computeFingerprint is null)
            return;

        await Parallel.ForEachAsync(items, new ParallelOptions
        {
            MaxDegreeOfParallelism = AppLimits.IoWorkers,
            CancellationToken = ct,
        }, async (item, token) =>
        {
            var fp = await computeFingerprint(item.SourceFilePath, token).ConfigureAwait(false);
            if (fp is not null)
            {
                item.PHash = fp.Value.PHash;
                item.ColorHistogram = fp.Value.Histogram;
            }
        }).ConfigureAwait(false);
    }

    public ArtworkId? ResolveReviewArtworkInput(string input, string? preferredProviderId)
    {
        var value = input.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return importProviders.Select(p => p.TryParseUrl(value)).FirstOrDefault(id => id is not null);

        if (value.Contains("://", StringComparison.Ordinal) || value.Any(char.IsWhiteSpace)) return null;
        var candidates = importProviders.Select(p => p.TryParseFilename(value))
            .Where(id => id is not null).DistinctBy(id => (id!.ProviderId, id.Id)).ToList();
        var source = ImportSourceSelection.Resolve(preferredProviderId,
            importProviders.Select(p => p.ProviderId).ToArray(), candidates.Select(id => id!.ProviderId));
        return source is null ? null : candidates.FirstOrDefault(id => string.Equals(id!.ProviderId, source, StringComparison.OrdinalIgnoreCase))
            ?? new ArtworkId(source, value);
    }

    public ArtworkId CreateManualArtworkId(string id)
    {
        var trimmed = id.Trim();

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https")
        {
            foreach (var provider in importProviders)
            {
                var parsed = provider.TryParseUrl(trimmed);
                if (parsed is not null) return parsed;
            }
        }

        foreach (var provider in importProviders)
        {
            var parsed = provider.TryParseFilename(trimmed);
            if (parsed is not null) return parsed;
        }
        return new(importProviders[0].ProviderId, trimmed);
    }

    /// <summary>
    /// Scans all library roots for author folders, returning deduplicated authors
    /// sorted by name. Used by the manual-assign picker.
    /// </summary>
    public async Task<List<(string Name, string Id, string ProviderId)>> GetKnownAuthorsAsync(CancellationToken ct)
    {
        if (authorProviders.Count == 0) return [];

        var config = await loadConfig().ConfigureAwait(false);

        return await Task.Run(() =>
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<(string Name, string Id, string ProviderId)>();
            var subfolder = config.ImportSubfolder.Trim();

            var allRoots = config.FolderPaths
                .Concat(config.CharacterFolderPaths)
                .Concat(config.CoordinateFolderPaths)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var root in allRoots)
            {
                if (!Directory.Exists(root)) continue;

                foreach (var authorProvider in authorProviders)
                {
                    var providerScopes = importProviders
                        .Where(p => p.ProviderId.Equals(authorProvider.ProviderId, StringComparison.OrdinalIgnoreCase))
                        .Select(p => destinationResolver.GetProviderScope(p.ProviderId))
                        .Append((Folder: "", UsesRatingFolders: true))
                        .DistinctBy(s => $"{s.Folder}\u001F{s.UsesRatingFolders}");

                    foreach (var providerScope in providerScopes)
                    {
                        foreach (var gameVersionFolder in ImportDestinationResolver.GetGameVersionFolderNames(config))
                        {
                            foreach (var ratingFolder in providerScope.UsesRatingFolders
                                ? ImportDestinationResolver.GetRatingFolderNames(config)
                                : [""])
                            {
                                var ratingDir = ImportDestinationPolicy.BuildTargetBase(
                                    root,
                                    subfolder,
                                    providerScope.Folder,
                                    gameVersionFolder,
                                    ratingFolder,
                                    null);
                                if (!Directory.Exists(ratingDir)) continue;
                                try
                                {
                                    foreach (var dir in Directory.EnumerateDirectories(ratingDir))
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        var parsed = authorProvider.TryParseFolderName(Path.GetFileName(dir));
                                        if (parsed is not null && seen.Add($"{parsed.Key.ProviderId}\u001F{parsed.Key.Id}"))
                                            result.Add((parsed.FolderDisplayName, parsed.Key.Id, parsed.Key.ProviderId));
                                    }
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex) { logger.LogError("Import.ScanAuthorDirectory", ex, ratingDir); }
                            }
                        }
                    }
                }
            }

            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return result;
        }, ct).ConfigureAwait(false);
    }

    private ArtworkId? TryParseFilenameAll(string fileName)
    {
        foreach (var provider in importProviders)
        {
            var id = provider.TryParseFilename(fileName);
            if (id is not null) return id;
        }
        return null;
    }

    /// <summary>
    /// Applies the post and creator provenance KoikatsuSceneFeed recorded for this card.
    /// </summary>
    private bool TryApplyFeedHandoff(ImportItem item)
    {
        if (_feedHandoff.Find(item.SourceFilePath) is not { } source)
            return false;

        var provider = destinationResolver.FindProvider(source.ProviderId);
        var parsed = source.PostUrl is { } url && provider is not null ? provider.TryParseUrl(url) : null;
        item.ArtworkId = parsed is not null
                         && string.Equals(parsed.ProviderId, source.ProviderId, StringComparison.OrdinalIgnoreCase)
            ? parsed
            : new ArtworkId(source.ProviderId, source.PostId);
        item.AuthorProviderId = source.ProviderId;
        item.AuthorId = source.CreatorId;
        item.AuthorName = source.CreatorName ?? source.CreatorId;
        return true;
    }
}
