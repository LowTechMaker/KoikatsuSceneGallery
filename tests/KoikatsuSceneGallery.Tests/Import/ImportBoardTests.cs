using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.ViewModels;
using SceneGallery.PluginSdk;

namespace KoikatsuSceneGallery.Tests;

public sealed class ImportBoardTests
{
    private static ImportBoard Board() => new(
        useVisualSimilarity: () => false,
        groupByVisualSimilarity: items => items.Select(item => new List<ImportItem> { item }).ToList(),
        rememberBaseline: _ => { },
        addBatchAuthorIfLoaded: (_, _, _) => { },
        ensureAuthorsLoaded: () => { });

    private static ImportItem Card(string name, string? authorId = null, ContentRating rating = ContentRating.AllAges)
        => new()
        {
            SourceFilePath = Path.Combine(Path.GetTempPath(), "board", name),
            AuthorId = authorId,
            AuthorName = authorId,
            AuthorProviderId = authorId is null ? null : "pixiv",
            Rating = rating,
            Status = ImportItemStatus.ReadyToImport,
        };

    private static ImportItem CardWithArtwork(string name, string artworkId, string providerId = "pixiv")
    {
        var card = Card(name);
        card.ArtworkId = new ArtworkId(providerId, artworkId);
        return card;
    }

    [Fact]
    public void AddingAnUnidentifiedCardWaitsForTheUnknownFlush()
    {
        using var board = Board();
        board.Items.Add(Card("unknown.png"));

        Assert.Empty(board.AnalyzingItems);
        Assert.Empty(board.UnknownGroups);

        board.FlushPendingUnknowns();

        var group = Assert.Single(board.UnknownGroups);
        Assert.Equal("unknown.png", Assert.Single(group.Files).FileName);
    }

    [Fact]
    public void AddingAnIdentifiedCardGoesToTheAnalyzingList()
    {
        using var board = Board();
        var card = CardWithArtwork("card.png", "123");
        board.Items.Add(card);

        Assert.Same(card, Assert.Single(board.AnalyzingItems));
    }

    [Fact]
    public void PlacingACardInTheTreeGroupsItByRatingAuthorAndArtwork()
    {
        using var board = Board();
        var card = CardWithArtwork("card.png", "123");
        card.AuthorId = "author";
        card.AuthorName = "Author";
        card.AuthorProviderId = "pixiv";
        card.Rating = ContentRating.R18;
        board.Items.Add(card);

        board.PlaceItemInTree(card);

        Assert.Empty(board.AnalyzingItems);
        var rating = Assert.Single(board.MatchedGroups);
        Assert.Equal(ContentRating.R18, rating.Rating);
        var author = Assert.Single(rating.Authors);
        Assert.Equal("author", author.AuthorId);
        var artwork = Assert.Single(author.Artworks);
        Assert.Equal("123", artwork.ArtworkId);
        Assert.Same(card, Assert.Single(artwork.Files));
    }

    [Fact]
    public void MovingToFetchFailedGroupsByArtworkId()
    {
        using var board = Board();
        var card = CardWithArtwork("card.png", "123");
        board.Items.Add(card);

        board.MoveFetchFailed(card);

        var group = Assert.Single(board.FetchFailedGroups);
        Assert.Equal("123", group.ArtworkId);
        Assert.Same(card, Assert.Single(group.Files));
    }

    [Fact]
    public void RemovingACardFromTheManualContainersEmptiesItsGroups()
    {
        using var board = Board();
        var card = CardWithArtwork("card.png", "123");
        card.AuthorId = "author";
        board.Items.Add(card);
        board.PlaceItemInTree(card);

        board.RemoveItemFromManualContainers(card);

        Assert.Empty(board.MatchedGroups);
        Assert.Empty(board.AnalyzingItems);
    }

    [Fact]
    public void MovingACardToUnknownCreatesAGroup()
    {
        using var board = Board();
        var card = Card("unknown.png");
        board.Items.Add(card);

        board.MoveToUnknown(card);

        var group = Assert.Single(board.UnknownGroups);
        Assert.Same(card, Assert.Single(group.Files));
    }

    [Fact]
    public void ClearingTheItemListResetsEveryGroup()
    {
        using var board = Board();
        var card = CardWithArtwork("card.png", "123");
        board.Items.Add(card);
        board.PlaceItemInTree(card);

        board.Items.Clear();

        Assert.Empty(board.AnalyzingItems);
        Assert.Empty(board.MatchedGroups);
        Assert.Empty(board.FetchFailedGroups);
        Assert.Empty(board.UnknownGroups);
    }
}
