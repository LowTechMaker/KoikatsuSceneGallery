using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Models;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Fetches remote artwork, author, and reverse-image metadata off the UI thread
/// and commits enriched fields through <see cref="AwaitedUiPublication"/>.
/// Checking <c>items.Contains(item)</c> on the UI dispatcher ensures cleared or
/// removed items are never revived before <see cref="ImportResolutionCoordinator{T}"/>
/// starts destination resolution.
/// </summary>
internal sealed class ImportRemoteLookupService(
    IReadOnlyList<IArtworkSource> importProviders,
    IReadOnlyList<IAuthorSource> authorProviders,
    Func<IReverseImageSearch?> getReverseImageSearch,
    IAppLogger logger)
{
    public IReverseImageSearch? ReverseImageSearch => getReverseImageSearch();

    public async Task EnrichAnalyzedItemsAsync(
        IReadOnlyList<ImportItem> validItems,
        ObservableCollection<ImportItem> items,
        Func<Action, bool> enqueue,
        CancellationToken ct)
    {
        // Deduplicate artwork IDs and fetch metadata from providers.
        // A local batch has no artwork ids, so this fetches nothing.
        var groups = validItems
            .Where(i => i.ArtworkId is not null)
            .GroupBy(i => ImportDestinationResolver.BuildArtworkIdentityKey(i.ArtworkId!))
            .ToList();

        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();

            var artworkId = group.First().ArtworkId!;
            var provider = FindProvider(artworkId.ProviderId);
            ArtworkInfo? info;
            try
            {
                info = provider is not null
                    ? await FetchInfoAsync(provider, artworkId, ct).ConfigureAwait(false)
                    : null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError("Import.FetchArtworkMetadata", ex, artworkId.Id);
                info = null;
            }

            await AwaitedUiPublication.InvokeAsync(enqueue, () =>
            {
                foreach (var item in group)
                {
                    if (!items.Contains(item)) continue;
                    if (info is not null)
                    {
                        item.FetchedArtworkInfo = info;
                        item.AuthorName = info.AuthorName;
                        item.AuthorId = info.AuthorId;
                        item.AuthorProviderId = artworkId.ProviderId;
                        item.Title = info.Title;
                        item.Rating = info.Rating;
                        item.Tags = info.Tags;
                    }
                    else
                    {
                        item.FetchedArtworkInfo = null;
                    }
                    item.Status = ImportItemStatus.ReadyToImport;
                }
                return true;
            }, ct).ConfigureAwait(false);
        }

        // Wait for readiness publication before indexing destinations.
        await AwaitedUiPublication.InvokeAsync(enqueue, () =>
        {
            foreach (var item in validItems.Where(i => i.ArtworkId is null && items.Contains(i)))
                item.Status = ImportItemStatus.ReadyToImport;
            return true;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>The artwork's metadata, or null when it is gone, could not be fetched, or no source handles it.</summary>
    public async Task<ArtworkInfo?> FetchArtworkInfoAsync(ArtworkId artworkId, CancellationToken ct)
    {
        var provider = FindProvider(artworkId.ProviderId);
        if (provider is null) return null;

        try
        {
            return await FetchInfoAsync(provider, artworkId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError("Import.FetchArtwork", ex, artworkId.Id);
            return null;
        }
    }

    public async Task<AuthorInfo?> FetchAuthorInfoAsync(
        AuthorKey authorKey,
        bool forceRefresh,
        CancellationToken ct)
    {
        var provider = FindAuthorProvider(authorKey.ProviderId);
        if (provider is null) return null;

        try
        {
            return await provider.GetAuthorAsync(authorKey, forceRefresh, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError("Import.FetchAuthor", ex, authorKey.Id);
            return null;
        }
    }

    public async Task<ReverseImageSearchResult?> SearchReverseImageAsync(
        string imagePath,
        CancellationToken ct)
    {
        var reverseImageSearch = getReverseImageSearch();
        if (reverseImageSearch is null)
            return null;

        try
        {
            return await reverseImageSearch.SearchAsync(imagePath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError("Import.ReverseImageSearch", ex, imagePath);
            return null;
        }
    }

    private IArtworkSource? FindProvider(string providerId)
        => importProviders.FirstOrDefault(p => p.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase));

    private IAuthorSource? FindAuthorProvider(string providerId)
        => authorProviders.FirstOrDefault(p => p.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Import treats Gone and Failed alike, as before: the card is imported
    /// without online metadata. The difference matters to re-fetch, not here.
    /// </summary>
    private static async Task<ArtworkInfo?> FetchInfoAsync(
        IArtworkSource provider,
        ArtworkId artworkId,
        CancellationToken ct)
    {
        var result = await provider.FetchAsync(artworkId, new ArtworkFetchOptions(), ct).ConfigureAwait(false);
        return result.Status == ArtworkFetchStatus.Found ? result.Info : null;
    }
}
