using SceneGallery.PluginSdk;

namespace SceneGallery.Plugin.Example;

/// <summary>
/// One capability: authors of folders named <c>example_&lt;id&gt;</c>. A plugin
/// may have several capability objects (artwork, authors, tags, ...) instead of
/// one class implementing every interface, which is what SDK 2.0 expects.
/// </summary>
internal sealed class ExampleAuthorSource(ExampleAuthorService authors) : IAuthorSource, IDisposable
{
    private bool _disposed;

    /// <summary>
    /// The platform's id. It keys the user's data — author folders, sidecars —
    /// so it must never change once released, and two capabilities of one
    /// plugin should report the same value.
    /// </summary>
    public string ProviderId => "example";

    /// <summary>
    /// Called on hot scan paths: pure, fast, and never throwing. Null when the
    /// folder name is not one of ours.
    /// </summary>
    public ParsedAuthor? TryParseFolderName(string folderName)
        => ExampleFolderParser.ParseId(folderName) is { } id
            ? new ParsedAuthor(new AuthorKey(ProviderId, id), folderName) : null;

    public Task<AuthorInfo?> GetAuthorAsync(AuthorKey key, bool forceRefresh, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        return key.ProviderId == ProviderId
            ? authors.GetAsync(key, ct)
            : Task.FromResult<AuthorInfo?>(null);
    }

    public string GetProfileUrl(AuthorKey key) => ExampleAuthorService.ProfileUrl(key.Id);

    public void Dispose() => _disposed = true;
}
