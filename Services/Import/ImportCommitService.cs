using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Commits resolved import batches to disk: promotes artwork folders, moves or
/// links card files, writes atomic post sidecars via <see cref="PostMetadataStore"/>,
/// and updates or invalidates library file indices. Uses unified UI-enqueue helpers
/// for status reporting and leaves post-commit state draining to callers using
/// <see cref="AsyncOperationDrain"/> (such as execution coordinators and <see cref="CardStateService"/>).
/// </summary>
internal sealed class ImportCommitService(
    ImportDestinationResolver destinationResolver,
    Func<Task<ImportRoutingConfig>> loadConfig,
    PostMetadataStore postMetadataStore,
    LibraryFileCache libraryFileCache,
    IAppLogger logger,
    Func<string, string>? formatArtworkConflictError = null,
    Func<string>? getFileExistsError = null)
{
    private readonly ImportFileExecutor _fileExecutor = new(logger, getFileExistsError);
    private readonly Func<string, string> _formatArtworkConflictError =
        formatArtworkConflictError ?? (fileName => $"A different file named {fileName} already exists in the artwork folder.");

    // The library's files by name across every configured root, for "does the library
    // already hold this file?". Rebuilt when the roots change or an import commits.
    private readonly Lock _libraryNamesGate = new();
    private (string Key, LibraryNameIndex Index)? _libraryNames;

    public async Task ImportAsync(
        ObservableCollection<ImportItem> items,
        Func<Action, bool> enqueue,
        CancellationToken ct)
    {
        var toImport = items
            .Where(i => i.Status == ImportItemStatus.ReadyToImport && i.DestinationPath is not null)
            .ToList();
        var preflightedItems = await PrepareArtworkPromotionsAsync(
            toImport,
            enqueue,
            ct).ConfigureAwait(false);
        await _fileExecutor.ExecuteAsync(
            preflightedItems,
            enqueue,
            ct,
            SaveFetchedMetadataAsync).ConfigureAwait(false);
    }

    /// <summary>
    /// Puts a link at <paramref name="destination"/> to the library's own copy of the card,
    /// binds the name to the post as an import would, and deletes the source as a consumed
    /// duplicate. Returns why it failed, or null.
    /// </summary>
    public async Task<string?> LinkToExistingAsync(
        ImportItem item,
        string destination,
        string existing,
        bool symbolic)
    {
        var document = PostMetadataMapper.ToImportDocument(item, []);
        var authorDirectory = item.AuthorDirectoryPath;
        var source = item.SourceFilePath;
        try
        {
            await Task.Run(() =>
            {
                if (symbolic) FileLinks.CreateSymbolicLink(destination, existing);
                else FileLinks.CreateHardLink(destination, existing);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }

        try
        {
            if (document is not null && authorDirectory is not null)
            {
                await postMetadataStore.WriteAsync(
                    authorDirectory,
                    document with { LocalFileNames = [Path.GetFileName(destination)] }).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError("Import.LinkSidecar", ex, destination);
        }

        RegisterCommittedLibraryFiles([destination]);
        try
        {
            await Task.Run(() => File.Delete(source)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError("Import.LinkDeleteSource", ex, source);
        }
        return null;
    }

    /// <summary>
    /// Writes the post sidecar for a library card given its source later, reporting a
    /// failure instead of logging it away. Throws when it could not be written.
    /// </summary>
    public async Task WriteLibraryCardSidecarAsync(ImportItem item, CancellationToken cancellationToken)
    {
        var info = item.FetchedArtworkInfo
            ?? throw new InvalidOperationException("The card has no fetched post.");
        var authorDirectory = item.AuthorDirectoryPath;
        if (string.IsNullOrWhiteSpace(authorDirectory) || string.IsNullOrWhiteSpace(item.DestinationPath))
            throw new InvalidOperationException("The card has no author folder.");
        var document = PostMetadataMapper.ToImportDocument(item, [Path.GetFileName(item.DestinationPath)])
            ?? throw new InvalidOperationException("The post could not be turned into a sidecar.");
        try
        {
            // False only means the sidecar already said all this; not a failure.
            await postMetadataStore.WriteAsync(authorDirectory, document, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("Reidentify.WritePostMetadata", ex,
                postMetadataStore.GetSidecarPath(authorDirectory, info.ArtworkId.ProviderId, info.ArtworkId.Id));
            throw;
        }
    }

    public void RegisterCommittedLibraryFiles(IEnumerable<string> destinationPaths)
    {
        libraryFileCache.RegisterCommittedFiles(destinationPaths);
        ForgetLibraryNames();
    }

    /// <summary>
    /// Causes the following resolution to rebuild its filename index from disk.
    /// </summary>
    public void InvalidateLibraryFileCache()
    {
        libraryFileCache.Invalidate();
        ForgetLibraryNames();
    }

    /// <summary>
    /// A question the import page can ask of the library: is there a file of this name,
    /// and of this size when one is given? The first call scans the library.
    /// </summary>
    public async Task<Func<string, long?, bool>> GetLibraryLookupAsync(CancellationToken ct)
    {
        var config = await loadConfig().ConfigureAwait(false);
        var roots = (config.FolderPaths ?? [])
            .Concat(config.CharacterFolderPaths ?? [])
            .Concat(config.CoordinateFolderPaths ?? [])
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var key = string.Join("\n", roots);

        lock (_libraryNamesGate)
        {
            if (_libraryNames is { } cached && cached.Key == key) return cached.Index.Has;
        }

        var index = await Task.Run(
            () => LibraryNameIndex.Build(roots, logger.LogError, ct), ct).ConfigureAwait(false);
        lock (_libraryNamesGate) _libraryNames = (key, index);
        return index.Has;
    }

    private Task<List<ImportItem>> PrepareArtworkPromotionsAsync(
        IReadOnlyList<ImportItem> items,
        Func<Action, bool> enqueue,
        CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            var blockedItems = new HashSet<ImportItem>();
            var promotionGroups = items
                .Where(ImportDestinationResolver.IsArtworkFolderImport)
                .GroupBy(
                    item => ImportDestinationResolver.BuildArtworkGroupKey(
                        item.AuthorDirectoryPath!,
                        item.ArtworkId!),
                    StringComparer.OrdinalIgnoreCase);

            foreach (var group in promotionGroups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var artworkItems = group.ToList();
                var first = artworkItems[0];
                var artworkDirectory = Path.GetDirectoryName(first.DestinationPath!)!;

                try
                {
                    var existingRootFiles = destinationResolver.FindRootArtworkFiles(
                        first.AuthorDirectoryPath!,
                        first.ArtworkId!,
                        cancellationToken);
                    var result = ArtworkPromotionService.PreflightAndPromote(
                        existingRootFiles,
                        artworkItems.Select(item => item.SourceFilePath).ToList(),
                        artworkDirectory,
                        cancellationToken);
                    if (result.Succeeded)
                        continue;

                    foreach (var item in artworkItems)
                        blockedItems.Add(item);
                    PublishGroupOutcome(
                        enqueue,
                        artworkItems,
                        ImportItemStatus.Skipped,
                        _formatArtworkConflictError(result.CollisionFileName ?? string.Empty));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    foreach (var item in artworkItems)
                        blockedItems.Add(item);
                    logger.LogError("Import.PromoteArtwork", ex, artworkDirectory);
                    PublishGroupOutcome(enqueue, artworkItems, ImportItemStatus.Failed, ex.Message);
                }
            }

            return items.Where(item => !blockedItems.Contains(item)).ToList();
        }, cancellationToken);

    private static void PublishGroupOutcome(
        Func<Action, bool> enqueue,
        IReadOnlyList<ImportItem> groupItems,
        ImportItemStatus status,
        string errorMessage)
    {
        enqueue(() =>
        {
            foreach (var item in groupItems)
            {
                item.Status = status;
                item.ErrorMessage = errorMessage;
            }
        });
    }

    private async Task SaveFetchedMetadataAsync(
        ImportItem item,
        CancellationToken cancellationToken)
    {
        var info = item.FetchedArtworkInfo;
        var authorDirectory = item.AuthorDirectoryPath;
        if (info is null || string.IsNullOrWhiteSpace(authorDirectory))
            return;

        try
        {
            var localFileNames = string.IsNullOrWhiteSpace(item.DestinationPath)
                ? []
                : new[] { Path.GetFileName(item.DestinationPath) };
            await postMetadataStore.WriteAsync(
                authorDirectory,
                PostMetadataMapper.ToImportDocument(item, localFileNames)!,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Import.WritePostMetadata",
                ex,
                postMetadataStore.GetSidecarPath(
                    authorDirectory,
                    info.ArtworkId.ProviderId,
                    info.ArtworkId.Id));
        }
    }

    private void ForgetLibraryNames()
    {
        lock (_libraryNamesGate) _libraryNames = null;
    }
}
