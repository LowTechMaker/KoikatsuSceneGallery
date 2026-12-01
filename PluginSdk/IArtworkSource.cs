namespace SceneGallery.PluginSdk;

/// <summary>Where imports from a provider go, below the configured import subfolder.</summary>
/// <param name="FolderName">Relative folder name; empty to put files straight into the import subfolder.</param>
/// <param name="UsesRatingFolders">Whether imports are split into G/R-18/R-18G folders.</param>
public sealed record ImportDestination(string FolderName, bool UsesRatingFolders);

/// <param name="PersistLocally">
/// Whether the plugin may keep the answer in its own cache. False for
/// look-ups that do not import anything, such as checking an author's posts.
/// </param>
/// <param name="BypassCache">
/// Ask the platform even when a cached copy exists, and replace that copy when
/// the artwork is found. Only sent to sources with <see cref="IArtworkSource.CanRefresh"/>.
/// </param>
public sealed record ArtworkFetchOptions(bool PersistLocally = true, bool BypassCache = false);

/// <summary>What became of one fetched artwork.</summary>
public enum ArtworkFetchStatus
{
    /// <summary>The platform answered with the artwork.</summary>
    Found,

    /// <summary>
    /// The platform says the artwork is not there: deleted, or made private.
    /// Asking again will not change that, so the host stops asking.
    /// </summary>
    Gone,

    /// <summary>
    /// No answer about the artwork: offline, rate limited, a server error, a
    /// challenge the user did not complete, or a response that could not be
    /// read. Asking again later may work.
    /// </summary>
    Failed,
}

/// <summary>
/// The answer for one artwork; <see cref="Info"/> is set only when
/// <see cref="Status"/> is Found.
/// </summary>
/// <remarks>
/// Keep Gone and Failed apart. A long re-fetch run meets many deleted
/// artworks, and the host stops a run after a streak of failures on the
/// assumption that the connection is broken; a deleted artwork reported as a
/// failure trips that for nothing.
/// </remarks>
public sealed record ArtworkFetchResult(ArtworkFetchStatus Status, ArtworkInfo? Info)
{
    public static ArtworkFetchResult Found(ArtworkInfo info) => new(ArtworkFetchStatus.Found, info);

    public static readonly ArtworkFetchResult Gone = new(ArtworkFetchStatus.Gone, null);

    public static readonly ArtworkFetchResult Failed = new(ArtworkFetchStatus.Failed, null);
}

/// <summary>
/// Resolves artwork metadata for card files, so they can be imported and
/// filed. The app calls the TryParse methods first (pure, no I/O), then
/// <see cref="FetchAsync"/> for each recognized artwork.
/// </summary>
public interface IArtworkSource : IProviderCapability
{
    /// <summary>Where imports go. May change when the user edits the plugin's settings.</summary>
    ImportDestination Destination { get; }

    /// <summary>
    /// Whether already-imported artworks can be fetched again with
    /// <see cref="ArtworkFetchOptions.BypassCache"/>. Opts the plugin into the
    /// host's bulk re-fetch of library metadata.
    /// </summary>
    bool CanRefresh { get; }

    /// <summary>Artwork identity from a downloaded file name. Pure, no I/O; null when it does not match.</summary>
    ArtworkId? TryParseFilename(string fileName);

    /// <summary>Artwork identity from a subfolder name such as "Title (123456789)". Pure, no I/O.</summary>
    ArtworkId? TryParseFolderName(string folderName);

    /// <summary>Artwork identity from an address such as "https://www.pixiv.net/artworks/123456". Pure, no I/O.</summary>
    ArtworkId? TryParseUrl(string url);

    /// <summary>Browser-openable address of the artwork. No I/O.</summary>
    string GetArtworkUrl(ArtworkId id);

    /// <summary>Fetches artwork metadata. Rate-limited by the plugin.</summary>
    Task<ArtworkFetchResult> FetchAsync(ArtworkId id, ArtworkFetchOptions options, CancellationToken ct);
}
