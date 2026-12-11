namespace SceneGallery.PluginSdk;

/// <summary>
/// Maps card folder names to author identities and resolves author profiles.
/// </summary>
public interface IAuthorSource : IProviderCapability
{
    /// <summary>
    /// Author identity from a single directory name. Called on hot scan paths:
    /// pure, fast, no I/O. Null when the name carries no recognizable author id.
    /// </summary>
    ParsedAuthor? TryParseFolderName(string folderName);

    /// <summary>
    /// The author's profile, from the plugin's cache when available
    /// (synchronously-completed task), otherwise over the network, rate-limited
    /// by the plugin. Null when the author cannot be resolved.
    /// </summary>
    Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct);

    /// <summary>Browser-openable profile address. No I/O.</summary>
    string GetProfileUrl(AuthorKey key);
}
