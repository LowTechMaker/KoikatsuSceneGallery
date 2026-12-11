using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class TagCloudSearchTests
{
    private static TagCloudEntry Tag(string name, int count, string? translated = null, params string[] aliases) =>
        new(name, translated, count, [$"post-{name}-{count}"])
        {
            MergedFrom = aliases,
        };

    [Fact]
    public void Search_EmptyOrWhitespaceQueryReturnsEmpty()
    {
        TagCloudProviderGroup[] groups =
        [
            new("pixiv", [Tag("原神", 12, "Genshin Impact")]),
            new("bepisdb", [Tag("uniform", 8)]),
        ];

        Assert.Empty(TagCloudSearch.Search(groups, null));
        Assert.Empty(TagCloudSearch.Search(groups, ""));
        Assert.Empty(TagCloudSearch.Search(groups, "   \t "));
    }

    [Fact]
    public void Search_KeepsMatchedPlatformsSeparateAndOmitsUnmatchedOnes()
    {
        TagCloudProviderGroup[] groups =
        [
            new("bepisdb", [Tag("school_uniform", 5), Tag("swimsuit", 10)]),
            new("pixiv", [Tag("制服", 20, "uniform"), Tag("風景", 30, "scenery")]),
            new("fanbox", []),
        ];

        var results = TagCloudSearch.Search(groups, "uniform");

        Assert.Equal(["bepisdb", "pixiv"], results.Select(g => g.ProviderId));
        Assert.Equal(["school_uniform"], results[0].Tags.Select(t => t.Name));
        Assert.Equal(["制服"], results[1].Tags.Select(t => t.Name));
    }

    [Fact]
    public void Search_MatchesRawTranslatedCustomLabelAndAliases()
    {
        TagCloudProviderGroup[] groups =
        [
            new("pixiv",
            [
                Tag("koikatsu", 4, null, "コイカツ!"),
                Tag("女の子", 10, "girl"),
                Tag("桜", 6),
            ]),
        ];

        Assert.Single(TagCloudSearch.Search(groups, "コイカツ")[0].Tags);
        Assert.Single(TagCloudSearch.Search(groups, "GIRL")[0].Tags);
        Assert.Equal(["桜"], TagCloudSearch.Search(
            groups,
            "sakura",
            labelResolver: (_, entry) => entry.Name == "桜" ? "Sakura" : entry.Display)[0].Tags.Select(t => t.Name));
    }

    [Fact]
    public void Search_RanksExactBeforePrefixBeforeSubstringAndHonorsCap()
    {
        TagCloudProviderGroup[] groups =
        [
            new("bepisdb",
            [
                Tag("dark_cat", 100),
                Tag("cat_ears", 50),
                Tag("cat", 10),
                Tag("catgirl", 20),
            ]),
        ];

        var full = TagCloudSearch.Search(groups, "cat");
        Assert.Equal(["cat", "cat_ears", "catgirl", "dark_cat"], full[0].Tags.Select(t => t.Name));

        var capped = TagCloudSearch.Search(groups, "cat", maxPerProvider: 2);
        Assert.Equal(["cat", "cat_ears"], capped[0].Tags.Select(t => t.Name));
    }
}
