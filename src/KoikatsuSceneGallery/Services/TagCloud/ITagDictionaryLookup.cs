using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// What <see cref="TagArticleStore"/> needs from the platform dictionary.
/// <see cref="TagDictionaryService"/> is the app's implementation; tests pass a
/// fake, so the store can be checked without plugins or resources.
/// </summary>
internal interface ITagDictionaryLookup
{
    bool IsAvailableFor(string providerId);

    string Language { get; }

    TagArticle? Cached(string providerId, string tag);

    Task<TagArticle?> FetchAsync(string providerId, string tag, CancellationToken token);

    Task WarmAsync(
        string providerId,
        IEnumerable<string> tags,
        Action<string, TagArticle> onResolved,
        CancellationToken token);
}
