namespace KoikatsuSceneGallery.Services;

/// <summary>The HKCU writes the launcher needs; the app implements it with the real registry, tests with a dictionary.</summary>
public interface ICurrentUserRegistry
{
    void SetDWord(string subKey, string name, int value);
}

/// <summary>
/// Unity's player preferences for the game and its studio. IllusionLaunchers writes
/// them next to setup.xml so the window opens at the chosen size even before the
/// game reads its own file; the value names carry Unity's fixed hash suffixes.
/// </summary>
public static class GameRegistrySettings
{
    public const string FullScreenValue = "Screenmanager Is Fullscreen mode_h3981298716";
    public const string HeightValue = "Screenmanager Resolution Height_h2627697771";
    public const string WidthValue = "Screenmanager Resolution Width_h182942802";
    public const string QualityValue = "UnityGraphicsQuality_h1669003810";
    public const string MonitorValue = "UnitySelectMonitor_h17969598";

    public static IReadOnlyList<string> SubKeys(ModGame game) => game switch
    {
        ModGame.KoikatsuSunshine =>
        [
            @"Software\illusion\KoikatsuSunshine\KoikatsuSunshine",
            @"Software\illusion\KoikatsuSunshine\CharaStudioV2",
        ],
        _ =>
        [
            @"Software\illusion\Koikatu\Koikatu",
            @"Software\illusion\Koikatu\CharaStudio",
        ],
    };

    public static void Apply(ICurrentUserRegistry registry, ModGame game, GameSetup setup)
    {
        foreach (var key in SubKeys(game))
        {
            registry.SetDWord(key, FullScreenValue, setup.FullScreen ? 1 : 0);
            registry.SetDWord(key, HeightValue, setup.Height);
            registry.SetDWord(key, WidthValue, setup.Width);
            // IllusionLaunchers always writes 2 here; quality itself lives in setup.xml.
            registry.SetDWord(key, QualityValue, 2);
            registry.SetDWord(key, MonitorValue, setup.Display);
        }
    }
}
