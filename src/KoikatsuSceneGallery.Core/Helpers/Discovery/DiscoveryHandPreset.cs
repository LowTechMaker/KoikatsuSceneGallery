namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Configurable per-hand card count presets for Random Discovery's rack mode,
/// inspired by classic tabletop and card games.
/// </summary>
public enum DiscoveryHandPreset
{
    FiveCardPoker = 0,
    UnoHand = 1,
    RummyTen = 2,
    PokerSuit = 3,
    TaiwanMahjong = 4,
}

public static class DiscoveryHandPresetExtensions
{
    /// <summary>Number of cards dealt per hand for the selected preset.</summary>
    public static int CardCount(this DiscoveryHandPreset preset) => preset switch
    {
        DiscoveryHandPreset.FiveCardPoker => 5,
        DiscoveryHandPreset.UnoHand => 7,
        DiscoveryHandPreset.RummyTen => 10,
        DiscoveryHandPreset.PokerSuit => 13,
        DiscoveryHandPreset.TaiwanMahjong => 16,
        _ => 13,
    };

    /// <summary>Maps a persisted/combo index safely back to a valid preset (defaulting to PokerSuit).</summary>
    public static DiscoveryHandPreset FromIndex(int index) => index switch
    {
        0 => DiscoveryHandPreset.FiveCardPoker,
        1 => DiscoveryHandPreset.UnoHand,
        2 => DiscoveryHandPreset.RummyTen,
        3 => DiscoveryHandPreset.PokerSuit,
        4 => DiscoveryHandPreset.TaiwanMahjong,
        _ => DiscoveryHandPreset.PokerSuit,
    };
}
