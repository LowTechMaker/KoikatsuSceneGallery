namespace SceneGallery.PluginSdk;

/// <summary>
/// Result returned by a reverse image search provider. The provider may resolve
/// an artwork id directly, or only enough author/title metadata for import.
/// </summary>
public sealed record ReverseImageSearchResult(
    string SearchProvider,
    ArtworkId? ArtworkId,
    string? Title,
    string AuthorName,
    string AuthorId,
    double Similarity,
    string? ThumbnailUrl,
    string? SourceUrl);

/// <summary>
/// Resolves a local card image through a reverse image search service. The
/// plugin owns the service's credentials and reads them from its own settings.
/// </summary>
public interface IReverseImageSearch : IPluginCapability
{
    /// <summary>Short display name of the service, e.g. "SauceNAO".</summary>
    string ServiceName { get; }

    /// <summary>
    /// Whether the service can be asked right now, e.g. an API key is set. The
    /// app hides the search when it cannot. No I/O.
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>Best match for the image, or null when there is none or the service could not answer.</summary>
    Task<ReverseImageSearchResult?> SearchAsync(string imagePath, CancellationToken ct);
}
