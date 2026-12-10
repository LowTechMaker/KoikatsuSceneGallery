using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests.Library;

public sealed class FacetIndexTests
{
    [Fact]
    public void BuildAuthorsGroupsByKeyCountsAndSortsAlphabetically()
    {
        var result = FacetIndex.BuildAuthors(
        [
            ("pixiv:2", "Zed"),
            ("pixiv:1", "Alice"),
            ("pixiv:2", "Zed"),
            ("", "MissingKey"),
            ("pixiv:3", "  "),
        ]);

        Assert.Equal(2, result.Count);
        Assert.Equal("Alice", result[0].Label);
        Assert.Equal(1, result[0].Count);
        Assert.Equal("Zed", result[1].Label);
        Assert.Equal(2, result[1].Count);
    }

    [Fact]
    public void BuildTagsMergesDuplicateRawNamesAndPreservesTranslation()
    {
        var result = FacetIndex.BuildTags(
        [
            new("swimsuit", null, 2, ["p1"]),
            new("swimsuit", "水着", 3, ["p2"]),
            new("beach", null, 1, ["p3"]),
        ]);

        Assert.Equal(2, result.Count);
        var beach = Assert.Single(result, e => e.Key == "beach");
        Assert.Equal("beach", beach.Label);
        Assert.Null(beach.RawName);
        Assert.Equal(1, beach.Count);

        var swimsuit = Assert.Single(result, e => e.Key == "swimsuit");
        Assert.Equal("水着", swimsuit.Label);
        Assert.Equal("swimsuit", swimsuit.RawName);
        Assert.Equal(5, swimsuit.Count);
    }

    [Fact]
    public void FilterMatchesBothLabelAndRawNameCaseInsensitively()
    {
        var entries = FacetIndex.BuildTags(
        [
            new("swimsuit", "水着", 3, ["p1"]),
            new("uniform", "制服", 2, ["p2"]),
        ]);

        Assert.Single(FacetIndex.Filter(entries, "SWIM"));
        Assert.Single(FacetIndex.Filter(entries, "水着"));
        Assert.Equal(2, FacetIndex.Filter(entries, "   ").Count);
        Assert.Empty(FacetIndex.Filter(entries, "nonexistent"));
    }
}
