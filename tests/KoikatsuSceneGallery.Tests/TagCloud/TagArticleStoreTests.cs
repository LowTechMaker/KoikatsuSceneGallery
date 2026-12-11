using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Tests;

public sealed class TagArticleStoreTests
{
    private static TagArticle Article(
        string tag, string? translation = null, string? aliasOf = null, string? url = null, string? summary = null)
        => new(tag, translation, null, summary, null, [], [], url, aliasOf);

    private static TagCloudEntry Tag(string name, int count = 1, string? translated = null)
        => new(name, translated, count, [$"post-{name}"]);

    private static TagCloudProviderGroup Group(string providerId, params TagCloudEntry[] tags) => new(providerId, tags);

    // ---- cached answers ----

    [Fact]
    public void LoadCachedReadsOnlyTagsNotYetKnown()
    {
        var dictionary = new FakeDictionary { Cache = { [("pixiv", "東方")] = Article("東方", "Touhou") } };
        var store = new TagArticleStore(dictionary);
        var group = Group("pixiv", Tag("東方"), Tag("原神"));

        store.LoadCached(group);
        store.LoadCached(group);

        Assert.True(store.TryGet("pixiv", "東方", out var article));
        Assert.Equal("Touhou", article.Translation);
        Assert.False(store.TryGet("pixiv", "原神", out _));
        // 東方 was known after the first pass, so only 原神 was asked again.
        Assert.Equal(new[] { "東方", "原神", "原神" }, dictionary.CachedAsks);
    }

    [Fact]
    public void APlatformWithoutADictionaryIsNeverAsked()
    {
        var dictionary = new FakeDictionary { Available = false };
        var store = new TagArticleStore(dictionary);
        var group = Group("pixiv", Tag("東方"));

        store.LoadCached(group);

        Assert.Empty(dictionary.CachedAsks);
        Assert.Empty(store.PendingFor(group));
        Assert.Same(group, store.Fold(group));
        Assert.Equal("東方", store.Label("pixiv", Tag("東方")));
    }

    // ---- labels ----

    [Fact]
    public void TheLabelPrefersTheDictionaryOverTheSidecar()
    {
        var dictionary = new FakeDictionary { Language = "en" };
        var store = new TagArticleStore(dictionary);
        store.Remember("pixiv", "東方", Article("東方", "Touhou Project"));

        Assert.Equal("Touhou Project", store.Label("pixiv", Tag("東方", translated: "Touhou")));
    }

    [Fact]
    public void TheLabelFallsBackToTheSidecarTranslation()
    {
        var store = new TagArticleStore(new FakeDictionary { Language = "en" });
        Assert.Equal("Touhou", store.Label("pixiv", Tag("東方", translated: "Touhou")));
    }

    [Fact]
    public void TheLabelRemembersWhatItReadFromTheCache()
    {
        var dictionary = new FakeDictionary
        {
            Language = "en",
            Cache = { [("pixiv", "東方")] = Article("東方", "Touhou") },
        };
        var store = new TagArticleStore(dictionary);

        Assert.Equal("Touhou", store.Label("pixiv", Tag("東方")));
        Assert.Equal("Touhou", store.Label("pixiv", Tag("東方")));

        Assert.True(store.TryGet("pixiv", "東方", out _));
        Assert.Single(dictionary.CachedAsks);
    }

    [Fact]
    public void ATranslationNotInTheReadersLanguageShowsTheTag()
    {
        // A Chinese reader is not shown an English stand-in.
        var store = new TagArticleStore(new FakeDictionary { Language = "zh-Hant" });
        store.Remember("pixiv", "東方", Article("東方", "Touhou"));

        Assert.Equal("東方", store.Label("pixiv", Tag("東方")));
    }

    [Fact]
    public void WithoutAPlatformTheLabelAsksNoDictionary()
    {
        var dictionary = new FakeDictionary { Language = "en" };
        var store = new TagArticleStore(dictionary);

        Assert.Equal("Touhou", store.Label("", Tag("東方", translated: "Touhou")));
        Assert.Empty(dictionary.CachedAsks);
    }

    // ---- aliases ----

    [Fact]
    public void KnownAliasesFoldIntoTheTagTheyName()
    {
        var store = new TagArticleStore(new FakeDictionary());
        store.Remember("pixiv", "koikatsu", Article("koikatsu", aliasOf: "コイカツ!"));
        var group = Group("pixiv", Tag("コイカツ!", 5), Tag("koikatsu", 2));

        var folded = store.Fold(group);

        var only = Assert.Single(folded.Tags);
        Assert.Equal("コイカツ!", only.Name);
        Assert.Equal(new[] { "koikatsu" }, only.MergedFrom);
    }

    [Fact]
    public void NoKnownAliasesLeaveTheGroupAlone()
    {
        var store = new TagArticleStore(new FakeDictionary());
        var group = Group("pixiv", Tag("コイカツ!", 5), Tag("koikatsu", 2));

        Assert.Equal(2, store.Fold(group).Tags.Count);
    }

    // ---- warming ----

    [Fact]
    public void PendingLeavesOutTagsAlreadyKnown()
    {
        var store = new TagArticleStore(new FakeDictionary());
        store.Remember("pixiv", "東方", Article("東方"));

        Assert.Equal(new[] { "原神" }, store.PendingFor(Group("pixiv", Tag("東方"), Tag("原神"))));
    }

    [Fact]
    public void PendingIsPerPlatform()
    {
        var store = new TagArticleStore(new FakeDictionary());
        store.Remember("fanbox", "東方", Article("東方"));

        Assert.Equal(new[] { "東方" }, store.PendingFor(Group("pixiv", Tag("東方"))));
    }

    [Fact]
    public async Task ATranslationChangesTheCloud()
    {
        var dictionary = new FakeDictionary { Remote = { ["東方"] = Article("東方", "Touhou") } };
        var store = new TagArticleStore(dictionary);

        Assert.True(await store.WarmAsync("pixiv", ["東方"], CancellationToken.None));
        Assert.True(store.TryGet("pixiv", "東方", out _));
    }

    [Fact]
    public async Task AnAliasWithoutATranslationStillChangesTheCloud()
    {
        var dictionary = new FakeDictionary { Remote = { ["koikatsu"] = Article("koikatsu", aliasOf: "コイカツ!") } };
        var store = new TagArticleStore(dictionary);

        Assert.True(await store.WarmAsync("pixiv", ["koikatsu"], CancellationToken.None));
    }

    [Fact]
    public async Task AnswersWithNothingToShowAreKeptButChangeNothing()
    {
        var dictionary = new FakeDictionary
        {
            Remote = { ["東方"] = Article("東方", translation: "  ", summary: "A shmup series.") },
        };
        var store = new TagArticleStore(dictionary);

        Assert.False(await store.WarmAsync("pixiv", ["東方", "原神"], CancellationToken.None));
        // Kept, so the next pass does not ask again; 原神 had no answer at all.
        Assert.True(store.TryGet("pixiv", "東方", out _));
        Assert.Equal(new[] { "原神" }, store.PendingFor(Group("pixiv", Tag("東方"), Tag("原神"))));
    }

    [Fact]
    public async Task CancellingTheWarmingReachesTheCaller()
    {
        var dictionary = new FakeDictionary { Remote = { ["東方"] = Article("東方", "Touhou") } };
        var store = new TagArticleStore(dictionary);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.WarmAsync("pixiv", ["東方"], cts.Token));
        Assert.False(store.TryGet("pixiv", "東方", out _));
    }

    // ---- single lookups ----

    [Fact]
    public async Task AFetchedArticleIsRemembered()
    {
        var dictionary = new FakeDictionary { Remote = { ["東方"] = Article("東方", "Touhou") } };
        var store = new TagArticleStore(dictionary);

        var article = await store.FetchAsync("pixiv", "東方", CancellationToken.None);

        Assert.NotNull(article);
        Assert.True(store.TryGet("pixiv", "東方", out var kept));
        Assert.Same(article, kept);
    }

    [Fact]
    public async Task NoAnswerLeavesTheTagUnknown()
    {
        var store = new TagArticleStore(new FakeDictionary());

        Assert.Null(await store.FetchAsync("pixiv", "東方", CancellationToken.None));
        Assert.False(store.TryGet("pixiv", "東方", out _));
    }

    // ---- article addresses ----

    [Fact]
    public void AParentsAddressFollowsAKnownArticlesShape()
    {
        var store = new TagArticleStore(new FakeDictionary());
        store.Remember("pixiv", "a", Article("a"));
        store.Remember("pixiv", "b", Article("b", url: "https://example.test/wiki/b"));

        Assert.Equal("https://example.test/wiki/" + Uri.EscapeDataString("東方 Project"),
            store.ArticleUrlFor("東方 Project"));
    }

    [Fact]
    public void WithoutAKnownAddressTheDefaultDictionaryIsUsed()
    {
        var store = new TagArticleStore(new FakeDictionary());
        store.Remember("pixiv", "a", Article("a", url: "   "));

        Assert.Equal(TagArticleStore.FallbackArticleBase + Uri.EscapeDataString("東方"), store.ArticleUrlFor("東方"));
    }

    [Fact]
    public void AnAddressWithoutAPathIsUsedAsItIs()
    {
        var store = new TagArticleStore(new FakeDictionary());
        store.Remember("pixiv", "a", Article("a", url: "opaque"));

        Assert.Equal("opaque", store.ArticleUrlFor("東方"));
    }

    private sealed class FakeDictionary : ITagDictionaryLookup
    {
        public bool Available { get; init; } = true;
        public string Language { get; init; } = "en";
        public Dictionary<(string ProviderId, string Tag), TagArticle> Cache { get; } = [];
        public Dictionary<string, TagArticle> Remote { get; } = [];
        public List<string> CachedAsks { get; } = [];

        public bool IsAvailableFor(string providerId) => Available;

        public TagArticle? Cached(string providerId, string tag)
        {
            CachedAsks.Add(tag);
            return Cache.GetValueOrDefault((providerId, tag));
        }

        public Task<TagArticle?> FetchAsync(string providerId, string tag, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Remote.GetValueOrDefault(tag));
        }

        public async Task WarmAsync(
            string providerId, IEnumerable<string> tags, Action<string, TagArticle> onResolved, CancellationToken token)
        {
            foreach (var tag in tags)
            {
                token.ThrowIfCancellationRequested();
                if (await FetchAsync(providerId, tag, token) is { } article) onResolved(tag, article);
            }
        }
    }
}
