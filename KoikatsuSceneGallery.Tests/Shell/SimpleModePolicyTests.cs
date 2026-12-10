using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Shell;

public sealed class SimpleModePolicyTests
{
    [Fact]
    public void NormalizeNullReturnsDefaultSix()
    {
        var result = SimpleModePolicy.Normalize(null);

        Assert.Equal(
            new[] { "discovery", "tags", "rating", "usage", "analytics", "import" },
            SimpleModePolicy.ToOrderedList(result));
    }

    [Fact]
    public void NormalizeDropsUnknownAndDuplicateTags()
    {
        var result = SimpleModePolicy.Normalize(
            ["home", "unknown", "authors", "home", "", "modupdates", "bogus"]);

        Assert.Equal(
            new[] { "home", "authors", "modupdates" },
            SimpleModePolicy.ToOrderedList(result));
    }

    [Fact]
    public void NormalizeEmptyPreservesEmptySet()
    {
        var result = SimpleModePolicy.Normalize([]);

        Assert.Empty(result);
    }

    [Fact]
    public void IsHiddenReturnsFalseWhenMasterDisabled()
    {
        var hidden = SimpleModePolicy.Normalize(SimpleModePolicy.AllItems);

        foreach (var tag in SimpleModePolicy.AllItems)
            Assert.False(SimpleModePolicy.IsHidden(enabled: false, hidden, tag));

        Assert.False(SimpleModePolicy.IsHidden(enabled: false, hidden, "localsources"));
    }

    [Fact]
    public void IsHiddenFollowsAuthorsForLocalSources()
    {
        var authorsHidden = SimpleModePolicy.Normalize(["authors"]);
        var authorsShown = SimpleModePolicy.Normalize(["discovery"]);

        Assert.True(SimpleModePolicy.IsHidden(enabled: true, authorsHidden, "authors"));
        Assert.True(SimpleModePolicy.IsHidden(enabled: true, authorsHidden, "localsources"));

        Assert.False(SimpleModePolicy.IsHidden(enabled: true, authorsShown, "authors"));
        Assert.False(SimpleModePolicy.IsHidden(enabled: true, authorsShown, "localsources"));
    }

    [Theory]
    [InlineData(false, new[] { "home", "recommended" }, "home")]
    [InlineData(true, new[] { "discovery" }, "home")]
    [InlineData(true, new[] { "home" }, "recommended")]
    [InlineData(true, new[] { "home", "recommended" }, "library")]
    public void StartPageFallsBackFromLauncherToRecommendedToLibrary(
        bool enabled, string[] hiddenTags, string expected)
    {
        var hidden = SimpleModePolicy.Normalize(hiddenTags);

        Assert.Equal(expected, SimpleModePolicy.StartPage(enabled, hidden));
    }

    [Fact]
    public void ToOrderedListMaintainsPaneOrderRegardlessOfInsertionOrder()
    {
        var set = new HashSet<string>(StringComparer.Ordinal)
        {
            "modupdates",
            "home",
            "rating",
            "authors",
        };

        Assert.Equal(
            new[] { "home", "authors", "rating", "modupdates" },
            SimpleModePolicy.ToOrderedList(set));
    }
}
