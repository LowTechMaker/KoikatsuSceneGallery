namespace KoikatsuSceneGallery.Services.ModUpdates;

/// <summary>The game a release asset names, if any.</summary>
public enum AssetGame
{
    /// <summary>No game token: the asset applies to every installed game (<see cref="RemoteArtifact.Game"/> is null).</summary>
    Generic,
    Koikatsu,
    KoikatsuSunshine,
    /// <summary>Names another game (AI Shoujo, Honey Select 2, …): skipped.</summary>
    OtherGame,
}

/// <summary>Decides which game a release asset's name says it is for, and whether it is worth reading.</summary>
public static class ReleaseAssetSelector
{
    // Prefixes that mean "this game". A token is only matched as a leading prefix or a bracketed segment.
    private static readonly string[] OtherGameTokens =
    [
        "AI_", "HS2_", "HS_", "EC_", "PH_", "PC_", "SBPR_", "AC_", "HC_", "SVS_", "AL_",
        "_AIGirl_", "_HoneySelect2_", "_EmotionCreators_", "_PlayHome_", "_IL2CPP_",
        "KKS_", // handled separately, but listed to keep the token list complete
        "KK_",  // likewise
    ];

    /// <summary>
    /// A release asset is read only when it is a zip, a dll or a zipmod. The game is read from the
    /// file name: <c>KK_</c> → Koikatsu, <c>KKS_</c> → Sunshine, <c>_Koikatsu_</c>/<c>_KoikatsuSunshine_</c>
    /// likewise; another game's token → <see cref="AssetGame.OtherGame"/>; nothing → <see cref="AssetGame.Generic"/>.
    /// </summary>
    public static AssetGame Classify(string fileName)
    {
        if (!IsReadableAsset(fileName)) return AssetGame.OtherGame;

        var name = fileName;
        if (HasToken(name, "KKS_") || ContainsSegment(name, "_KoikatsuSunshine_"))
            return AssetGame.KoikatsuSunshine;
        if (HasToken(name, "KK_") || ContainsSegment(name, "_Koikatsu_"))
            return AssetGame.Koikatsu;

        foreach (var token in OtherGameTokens)
        {
            if (token is "KK_" or "KKS_") continue;
            if (HasToken(name, token) || ContainsSegment(name, token))
                return AssetGame.OtherGame;
        }
        return AssetGame.Generic;
    }

    /// <summary>The extensions a source can read.</summary>
    public static bool IsReadableAsset(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".zipmod", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Maps a classified asset to the game a <see cref="RemoteArtifact"/> records (null for generic).</summary>
    public static ModGame? ToModGame(AssetGame game) => game switch
    {
        AssetGame.Koikatsu => ModGame.Koikatsu,
        AssetGame.KoikatsuSunshine => ModGame.KoikatsuSunshine,
        _ => null,
    };

    private static bool HasToken(string name, string token)
        => name.StartsWith(token, StringComparison.OrdinalIgnoreCase);

    private static bool ContainsSegment(string name, string token)
        => name.Contains(token, StringComparison.OrdinalIgnoreCase);
}
