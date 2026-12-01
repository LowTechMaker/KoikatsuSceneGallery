namespace SceneGallery.PluginSdk;

/// <summary>
/// Finds every post an author has published at a platform, starting from the
/// address of the author's page.
/// <para>
/// The app uses it to check an author's posts one by one against the cards a
/// user has dropped in. Listing is the cheap half: each post still has to be
/// fetched through the plugin's <see cref="IArtworkSource"/>, which is rate-limited.
/// </para>
/// </summary>
public interface IAuthorPostSource : IProviderCapability
{
    /// <summary>
    /// The author from the address of their page, e.g.
    /// "https://www.pixiv.net/users/12345678". Pure, no I/O; null when the
    /// address is not an author page of this provider.
    /// </summary>
    AuthorKey? TryParseAuthorUrl(string url);

    /// <summary>
    /// The author's posts, newest first. Null when the author cannot be listed
    /// (not found, offline, the platform refused); an author with no posts is
    /// an empty list, not null.
    /// </summary>
    Task<IReadOnlyList<ArtworkId>?> ListPostsAsync(AuthorKey author, CancellationToken ct);
}
