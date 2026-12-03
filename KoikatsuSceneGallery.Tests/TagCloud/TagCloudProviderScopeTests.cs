using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class TagCloudProviderScopeTests
{
    private static TagCloudProviderGroup Group(string providerId)
        => new(providerId, [new TagCloudEntry("tag", null, 1, ["k"])]);

    private static readonly IReadOnlyList<TagCloudProviderGroup> Groups =
        [Group("pixiv"), Group("local"), Group("Fanbox")];

    [Fact]
    public void AllKeepsEveryGroupInOrder()
        => Assert.Same(Groups, TagCloudProviderScope.Scope(Groups, CardOriginSelection.All));

    [Fact]
    public void APlatformKeepsOnlyItsOwnGroupIgnoringCase()
    {
        var scoped = TagCloudProviderScope.Scope(Groups, CardOriginSelection.For("fanbox"));
        Assert.Equal(new[] { "Fanbox" }, scoped.Select(group => group.ProviderId));
    }

    [Fact]
    public void APlatformWithNoTagsKeepsNothing()
        => Assert.Empty(TagCloudProviderScope.Scope(Groups, CardOriginSelection.For("twitter")));

    [Fact]
    public void NoSourceNamesNoPlatformSoKeepsNothing()
        => Assert.Empty(TagCloudProviderScope.Scope(Groups, CardOriginSelection.NoSource));

    [Fact]
    public void FindIgnoresCase()
        => Assert.Same(Groups[0], TagCloudProviderScope.Find(Groups, "PIXIV"));

    [Theory]
    [InlineData("twitter")]
    [InlineData(null)]
    [InlineData("")]
    public void FindReturnsNullForAnUnknownPlatform(string? providerId)
        => Assert.Null(TagCloudProviderScope.Find(Groups, providerId));

    [Fact]
    public void FindInNoGroupsReturnsNull()
        => Assert.Null(TagCloudProviderScope.Find([], "pixiv"));

    [Theory]
    [InlineData("pixiv", 0)]
    [InlineData("LOCAL", 1)]
    [InlineData("fanbox", 2)]
    public void TheShownPlatformKeepsItsPlaceInTheBar(string rendered, int expected)
        => Assert.Equal(expected, TagCloudProviderScope.IndexToKeep(Groups, rendered));

    [Theory]
    [InlineData("twitter")]
    [InlineData(null)]
    public void WithoutTheShownPlatformTheBarStartsAtTheFirst(string? rendered)
        => Assert.Equal(0, TagCloudProviderScope.IndexToKeep(Groups, rendered));

    [Fact]
    public void AnEmptyBarStartsAtZero()
        => Assert.Equal(0, TagCloudProviderScope.IndexToKeep([], "pixiv"));
}
