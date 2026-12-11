using System.Text.Json;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// The index the Studio plugin reads (SceneGallery-InGamePicker docs/contract.md v1):
/// field mapping, the rating fallbacks, and the JSON shape the plugin parses.
/// </summary>
public sealed class StudioIndexBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 21, 30, 0, TimeSpan.FromHours(8));

    private static StudioCardInput Card(string path, string kind = StudioCardKind.Scene, int? rating = 0,
        GameVersion game = GameVersion.Koikatsu, string? title = "t", string? author = "a") =>
        new(path, kind, game, title, author, ["tag"], rating, 1280, 720, new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Local), null);

    private static StudioIndexDocument Build(
        IEnumerable<StudioCardInput> cards,
        bool modAnalysis = true,
        Func<StudioCardInput, CardFacts?>? facts = null,
        Func<string, CardState?>? states = null,
        Func<string, int?>? ratings = null,
        ModGame game = ModGame.Koikatsu) =>
        StudioIndexBuilder.Build(game, Now, modAnalysis, cards,
            facts ?? (_ => new CardFacts("abc", 1, ["mod.a"])),
            states ?? (_ => null),
            ratings ?? (_ => null));

    [Fact]
    public void HeaderNamesTheFormatVersionAndInstallGame()
    {
        var document = Build([], game: ModGame.KoikatsuSunshine);

        Assert.Equal("scenegallery-studio-index", document.Format);
        Assert.Equal(1, document.Version);
        Assert.Equal("KoikatsuSunshine", document.Game);
        Assert.Equal(Now, document.GeneratedAt);
    }

    [Fact]
    public void CardsAreOrderedByPathWhateverTheInputOrder()
    {
        var document = Build([Card(@"C:\b.png"), Card(@"C:\A.png"), Card(@"C:\c.png")]);

        Assert.Equal([@"C:\A.png", @"C:\b.png", @"C:\c.png"], document.Cards.Select(card => card.Path));
    }

    [Fact]
    public void StateCarriesTheFlagsUsesAndUserRating()
    {
        var used = new DateTimeOffset(2026, 12, 1, 22, 0, 0, TimeSpan.FromHours(8));
        var state = new CardState("abc", "x.png", Queued: false, Liked: true, Hidden: false, used, 3, used);

        var card = Build([Card(@"C:\x.png")], states: _ => state, ratings: _ => 2).Cards.Single();

        Assert.Equal(new StudioIndexCardState(false, true, false, 3, used, 2), card.State);
    }

    [Fact]
    public void ACardWithNoStoredStateHasAnEmptyState()
    {
        var card = Build([Card(@"C:\x.png")]).Cards.Single();

        Assert.Equal(StudioIndexCardState.Empty, card.State);
    }

    [Fact]
    public void ASceneKeepsTheRatingTheGalleryShows()
    {
        var state = new CardState("abc", "x.png", false, false, false, null, 0, Now, FiledRating: 2);

        var card = Build([Card(@"C:\x.png", rating: 1)], states: _ => state, ratings: _ => 0).Cards.Single();

        Assert.Equal(1, card.Rating);
    }

    [Theory]
    [InlineData(null, null, 0)]
    [InlineData(null, 2, 2)]
    [InlineData(1, 2, 2)]
    [InlineData(1, null, 0)]
    public void ACharacterIgnoresAUserRatingAndFallsBackToTheFiledOneThenG(int? userRating, int? filed, int expected)
    {
        var state = new CardState("abc", "x.png", false, false, false, null, 0, Now, filed);

        var card = Build([Card(@"C:\x.png", kind: StudioCardKind.Character, rating: null)],
            states: _ => state, ratings: _ => userRating).Cards.Single();

        Assert.Equal(expected, card.Rating);
        Assert.Null(card.State.UserRating);
    }

    [Fact]
    public void ACoordinateWithoutStateExportsNoUserRating()
    {
        var card = Build([Card(@"C:\o.png", kind: StudioCardKind.Coordinate, rating: null)], ratings: _ => 2).Cards.Single();

        Assert.Null(card.State.UserRating);
        Assert.Equal(0, card.Rating);
    }

    [Fact]
    public void SexIsOnlyGivenForCharacters()
    {
        var document = Build([Card(@"C:\s.png"), Card(@"C:\c.png", kind: StudioCardKind.Character), Card(@"C:\o.png", kind: StudioCardKind.Coordinate)]);

        Assert.Equal(1, document.Cards.Single(card => card.Kind == StudioCardKind.Character).Sex);
        Assert.All(document.Cards.Where(card => card.Kind != StudioCardKind.Character), card => Assert.Null(card.Sex));
    }

    [Fact]
    public void RequiredModsAreLeftOutWhenTheModCheckIsOff()
    {
        Assert.Equal(["mod.a"], Build([Card(@"C:\x.png")]).Cards.Single().RequiredMods);
        Assert.Null(Build([Card(@"C:\x.png")], modAnalysis: false).Cards.Single().RequiredMods);
    }

    [Fact]
    public void UnknownFactsLeaveTheHashNull()
    {
        var card = Build([Card(@"C:\x.png")], facts: _ => null).Cards.Single();

        Assert.Null(card.Hash);
        Assert.Null(card.RequiredMods);
    }

    [Fact]
    public void BlankTitlesAndAuthorsBecomeNull()
    {
        var card = Build([Card(@"C:\x.png", title: " ", author: "")]).Cards.Single();

        Assert.Null(card.Title);
        Assert.Null(card.Author);
    }

    [Theory]
    [InlineData(GameVersion.Koikatsu, "Koikatsu")]
    [InlineData(GameVersion.KoikatsuSunshine, "KoikatsuSunshine")]
    [InlineData(GameVersion.Unknown, "Unknown")]
    public void GameNamesMatchTheContract(GameVersion game, string expected)
        => Assert.Equal(expected, Build([Card(@"C:\x.png", game: game)]).Cards.Single().Game);

    [Fact]
    public void JsonUsesTheContractNamesAndWritesNulls()
    {
        var document = Build([Card(@"C:\x.png", title: "海")], facts: _ => new CardFacts(null, null, null));

        var json = JsonSerializer.Serialize(document, StudioCompanionJson.Options);
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;
        var card = root.GetProperty("cards")[0];

        Assert.Equal("scenegallery-studio-index", root.GetProperty("format").GetString());
        Assert.True(root.GetProperty("modAnalysis").GetBoolean());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("hash").ValueKind);
        Assert.Equal(JsonValueKind.Null, card.GetProperty("thumb").ValueKind);
        Assert.Equal(JsonValueKind.Null, card.GetProperty("sex").ValueKind);
        Assert.Equal("scene", card.GetProperty("kind").GetString());
        Assert.Equal(1280, card.GetProperty("width").GetInt32());
        Assert.False(card.GetProperty("state").GetProperty("queued").GetBoolean());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("state").GetProperty("lastUsedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, card.GetProperty("state").GetProperty("userRating").ValueKind);
        // Titles stay readable in the file rather than \u-escaped.
        Assert.Contains("\"title\":\"海\"", json);
    }

    [Fact]
    public void PathsLiveUnderUserDataSceneGallery()
    {
        Assert.Equal(@"E:\Game\UserData\SceneGallery\index.json", StudioCompanionPaths.Index(@"E:\Game"));
        Assert.Equal(@"E:\Game\UserData\SceneGallery\inbox", StudioCompanionPaths.Inbox(@"E:\Game"));
        Assert.Equal(@"E:\Game\UserData\SceneGallery\inbox\rejected", StudioCompanionPaths.Rejected(@"E:\Game"));
    }
}
