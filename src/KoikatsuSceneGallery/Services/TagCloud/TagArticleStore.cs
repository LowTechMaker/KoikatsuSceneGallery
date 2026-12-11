using KoikatsuSceneGallery.Helpers;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// The tag cloud page's platform dictionary answers, keyed by provider + raw
/// tag. Only ever read from the plugin's own cache when the cloud is built, so
/// a cold start renders at once; <see cref="WarmAsync"/> fills in the rest and
/// tells the page whether the cloud needs re-placing, in one go rather than
/// nudging words about as each answer lands.
/// </summary>
/// <remarks>
/// Holds no UI state and starts no work of its own: the page owns the
/// cancellation and decides whether its cloud is still the one on screen.
/// Used from the UI thread only, like the dictionary it replaces.
/// </remarks>
internal sealed class TagArticleStore(ITagDictionaryLookup dictionary)
{
    /// <summary>Where a parent tag's article is when no known article gives a better address.</summary>
    internal const string FallbackArticleBase = "https://dic.pixiv.net/a/";

    private readonly Dictionary<(string ProviderId, string TagName), TagArticle> _articles = [];

    public bool IsAvailableFor(string providerId) => dictionary.IsAvailableFor(providerId);

    public bool TryGet(string providerId, string tagName, out TagArticle article)
        => _articles.TryGetValue((providerId, tagName), out article!);

    public void Remember(string providerId, string tagName, TagArticle article)
        => _articles[(providerId, tagName)] = article;

    /// <summary>
    /// Fills the store from whatever the plugin already holds.
    /// Cache-only and synchronous by design: the cloud must appear now.
    /// </summary>
    public void LoadCached(TagCloudProviderGroup group)
    {
        if (!dictionary.IsAvailableFor(group.ProviderId)) return;
        foreach (var tag in group.Tags)
        {
            var key = (group.ProviderId, tag.Name);
            if (_articles.ContainsKey(key)) continue;
            if (dictionary.Cached(group.ProviderId, tag.Name) is { } article)
                _articles[key] = article;
        }
    }

    /// <summary>
    /// Merges the platform's alias tags into the tags they name.
    /// </summary>
    /// <remarks>
    /// Only the provider decides what is an alias; nothing here inspects a tag.
    /// Before the dictionary has been warmed there are no answers yet, so the
    /// first view shows the spellings separately and the fold arrives with the
    /// same pass that brings the translations.
    /// </remarks>
    public TagCloudProviderGroup Fold(TagCloudProviderGroup group)
    {
        if (!dictionary.IsAvailableFor(group.ProviderId)) return group;
        return TagAliasFold.Fold([group], name =>
            _articles.TryGetValue((group.ProviderId, name), out var article) ? article.AliasOf : null)[0];
    }

    /// <summary>
    /// What the word says. The platform dictionary is asked first, because it
    /// answers in the language being read now, while a sidecar's translation
    /// was fixed at import in whatever language the plugin asked for then.
    /// Either only counts when it is really in the reader's language — see
    /// <see cref="TagTranslationPolicy"/>; otherwise the tag itself is shown.
    /// </summary>
    public string Label(string providerId, TagCloudEntry tag)
    {
        string? dictTranslation = null;
        if (!string.IsNullOrEmpty(providerId))
        {
            if (_articles.TryGetValue((providerId, tag.Name), out var article))
                dictTranslation = article.Translation;
            else if (dictionary.IsAvailableFor(providerId) && dictionary.Cached(providerId, tag.Name) is { } cached)
            {
                _articles[(providerId, tag.Name)] = cached;
                dictTranslation = cached.Translation;
            }
        }
        return TagTranslationPolicy.Label(dictionary.Language, tag.Name, dictTranslation, tag.TranslatedName);
    }

    /// <summary>The group's tags that have no answer yet; empty when the platform has no dictionary.</summary>
    public string[] PendingFor(TagCloudProviderGroup group)
    {
        if (!dictionary.IsAvailableFor(group.ProviderId)) return [];
        var providerId = group.ProviderId;
        return group.Tags
            .Select(tag => tag.Name)
            .Where(name => !_articles.ContainsKey((providerId, name)))
            .ToArray();
    }

    /// <summary>
    /// Looks <paramref name="pending"/> up and stores each answer as it lands.
    /// True when any answer changes the cloud, so the page re-places it once.
    /// </summary>
    /// <remarks>
    /// An alias changes the cloud as much as a label does: most of them
    /// (koikatsu, koikatsu!) carry no translation at all, so testing the label
    /// alone left their fold unapplied. Cancellation propagates to the caller.
    /// </remarks>
    public async Task<bool> WarmAsync(string providerId, IReadOnlyList<string> pending, CancellationToken token)
    {
        var changed = false;
        await dictionary.WarmAsync(providerId, pending, (name, article) =>
        {
            _articles[(providerId, name)] = article;
            if (!string.IsNullOrWhiteSpace(article.Translation)
                || !string.IsNullOrWhiteSpace(article.AliasOf)) changed = true;
        }, token);
        return changed;
    }

    /// <summary>Looks one tag up and stores the answer, if there is one.</summary>
    public async Task<TagArticle?> FetchAsync(string providerId, string tagName, CancellationToken token)
    {
        var article = await dictionary.FetchAsync(providerId, tagName, token);
        if (article is not null) _articles[(providerId, tagName)] = article;
        return article;
    }

    /// <summary>
    /// The parent's own article address, derived from one the provider gave
    /// for another tag so the app does not hard-code a platform's URL shape.
    /// </summary>
    public string ArticleUrlFor(string tag)
    {
        var template = _articles.Values.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.ArticleUrl))?.ArticleUrl;
        if (template is null) return FallbackArticleBase + Uri.EscapeDataString(tag);
        var cut = template.LastIndexOf('/');
        return cut < 0 ? template : template[..(cut + 1)] + Uri.EscapeDataString(tag);
    }
}
