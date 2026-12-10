using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// What the app knows about one card when it builds the index: taken from the
/// gallery's card objects on the UI thread, then handed to
/// <see cref="StudioIndexBuilder"/> off it.
/// </summary>
/// <param name="Rating">
/// For scenes, the rating the gallery shows (<c>SceneRating.Resolve</c>). For
/// characters and outfits, which have no post rating, null: the builder falls
/// back to the user's rating, then the filed one, then G.
/// </param>
internal sealed record StudioCardInput(
    string Path,
    string Kind,
    GameVersion Game,
    string? Title,
    string? Author,
    IReadOnlyList<string> Tags,
    int? Rating,
    int Width,
    int Height,
    DateTime Modified,
    string? Thumb);

/// <summary>
/// Turns the gallery's cards, their facts and the user's states into the
/// index document. Pure: no file is read here, so the mapping is testable.
/// </summary>
internal static class StudioIndexBuilder
{
    public static StudioIndexDocument Build(
        ModGame installGame,
        DateTimeOffset generatedAt,
        bool modAnalysis,
        IEnumerable<StudioCardInput> cards,
        Func<StudioCardInput, CardFacts?> factsOf,
        Func<string, CardState?> stateOf,
        Func<string, int?> userRatingOf)
    {
        var built = new List<StudioIndexCard>();
        foreach (var card in cards.OrderBy(card => card.Path, StringComparer.OrdinalIgnoreCase))
        {
            var facts = factsOf(card);
            var state = stateOf(card.Path);
            // The user's own rating exists for scene cards only (contract §2); a stray
            // entry for a character or coordinate path is not exported.
            var userRating = card.Kind == StudioCardKind.Scene ? Clamp(userRatingOf(card.Path)) : null;
            built.Add(new StudioIndexCard(
                Hash: facts?.Hash,
                Path: card.Path,
                Kind: card.Kind,
                Game: GameName(card.Game),
                Title: string.IsNullOrWhiteSpace(card.Title) ? null : card.Title,
                Author: string.IsNullOrWhiteSpace(card.Author) ? null : card.Author,
                Tags: card.Tags,
                Rating: Clamp(card.Rating) ?? userRating ?? Clamp(state?.FiledRating) ?? 0,
                Sex: card.Kind == StudioCardKind.Character ? facts?.Sex : null,
                Width: card.Width,
                Height: card.Height,
                Modified: new DateTimeOffset(card.Modified),
                Thumb: card.Thumb,
                RequiredMods: modAnalysis ? facts?.RequiredMods : null,
                State: StateOf(state, userRating)));
        }

        return new StudioIndexDocument(
            StudioIndexDocument.FormatName,
            StudioIndexDocument.CurrentVersion,
            generatedAt,
            installGame == ModGame.KoikatsuSunshine ? StudioGameName.KoikatsuSunshine : StudioGameName.Koikatsu,
            modAnalysis,
            built);
    }

    public static string GameName(GameVersion game) => game switch
    {
        GameVersion.Koikatsu => StudioGameName.Koikatsu,
        GameVersion.KoikatsuSunshine => StudioGameName.KoikatsuSunshine,
        _ => StudioGameName.Unknown,
    };

    private static StudioIndexCardState StateOf(CardState? state, int? userRating) => state is null
        ? StudioIndexCardState.Empty with { UserRating = userRating }
        : new StudioIndexCardState(
            state.Queued, state.Liked, state.Hidden, state.UseCount, state.LastUsedAt, userRating);

    private static int? Clamp(int? rating) => rating is { } value ? Math.Clamp(value, 0, 2) : null;
}
