namespace KoikatsuSceneGallery.Services;

/// <summary>What the launcher can start in a game folder.</summary>
public enum LaunchTarget
{
    Game,
    Studio,
    /// <summary>KK's official VR (<c>KoikatuVR.exe</c>) or KKS_VR's main game (<c>KoikatsuSunshine.exe --vr</c>).</summary>
    GameVr,
    /// <summary>KKS_VR's studio (<c>CharaStudio.exe --vr</c>).</summary>
    StudioVr,
    /// <summary>KKS's official VR module (<c>KoikatsuSunshine_VR.exe</c>, Free H only).</summary>
    OfficialVr,
    /// <summary>KKS's official studio VR viewer (<c>VRTheater.exe</c>).</summary>
    VrTheater,
}

/// <summary>Independent launcher execution slots: one Game and one Studio may run concurrently.</summary>
public enum LaunchSlot
{
    Game,
    Studio,
}

public static class LaunchTargetExtensions
{
    public static LaunchSlot ToSlot(this LaunchTarget target) => target switch
    {
        LaunchTarget.Studio or LaunchTarget.StudioVr => LaunchSlot.Studio,
        _ => LaunchSlot.Game,
    };
}

/// <summary>One thing the launcher can start: an exe in the game folder and its arguments.</summary>
public sealed record LaunchOption(LaunchTarget Target, string ExePath, string Arguments = "")
{
    public bool IsVr => Target is not (LaunchTarget.Game or LaunchTarget.Studio);
    public LaunchSlot Slot => Target.ToSlot();
}

/// <summary>What a game folder holds, as far as the launcher cares.</summary>
public sealed record GameInstallInfo(
    string Folder,
    ModGame? Game,
    IReadOnlyList<LaunchOption> Options,
    bool HasBepInEx,
    string? KKManagerPath,
    bool PathTooLong)
{
    public bool Exists => Directory.Exists(Folder);
    public LaunchOption? Option(LaunchTarget target) => Options.FirstOrDefault(option => option.Target == target);
}

/// <summary>
/// Reads a game folder the way IllusionLaunchers does: which exes are there decides
/// what can be started. Names and the VR checks follow IllusionLaunchers' KK and KKS
/// launchers (src/Koikatsu, src/Koikatsu Sunshine).
/// </summary>
public static class GameInstallProbe
{
    public const string KoikatsuExe = "Koikatu.exe";
    public const string KoikatsuPartyExe = "Koikatsu Party.exe";
    public const string KoikatsuVrExe = "KoikatuVR.exe";
    public const string SunshineExe = "KoikatsuSunshine.exe";
    public const string SunshineVrExe = "KoikatsuSunshine_VR.exe";
    public const string VrTheaterExe = "VRTheater.exe";
    public const string StudioExe = "CharaStudio.exe";
    public const string KKManagerExe = "KKManager.exe";
    public const string VrArgument = "--vr";

    /// <summary>IllusionLaunchers warns from this length on: the game misbehaves on long paths.</summary>
    public const int LongPathWarningLength = 75;

    /// <summary>Which game a folder holds, from its exes; null when neither is there.</summary>
    public static ModGame? DetectGame(string folder)
    {
        if (File.Exists(Path.Combine(folder, SunshineExe))) return ModGame.KoikatsuSunshine;
        if (File.Exists(Path.Combine(folder, KoikatsuExe)) || File.Exists(Path.Combine(folder, KoikatsuPartyExe)))
            return ModGame.Koikatsu;
        return null;
    }

    /// <param name="game">The game the user said the folder holds; detected from the exes when null.</param>
    public static GameInstallInfo Probe(string folder, ModGame? game = null)
    {
        var tooLong = folder.Length >= LongPathWarningLength;
        if (!Directory.Exists(folder))
            return new GameInstallInfo(folder, game, [], HasBepInEx: false, KKManagerPath: null, tooLong);

        game ??= DetectGame(folder);
        var options = new List<LaunchOption>();
        string Exe(string name) => Path.Combine(folder, name);
        void AddIfExists(LaunchTarget target, string name, string arguments = "")
        {
            if (File.Exists(Exe(name))) options.Add(new LaunchOption(target, Exe(name), arguments));
        }

        if (game == ModGame.KoikatsuSunshine)
        {
            AddIfExists(LaunchTarget.Game, SunshineExe);
            AddIfExists(LaunchTarget.Studio, StudioExe);
            var vrPlugins = Path.Combine(folder, "BepInEx", "plugins", "KKS_VR");
            if (File.Exists(Path.Combine(vrPlugins, "KKS_MainGameVR.dll"))) AddIfExists(LaunchTarget.GameVr, SunshineExe, VrArgument);
            if (File.Exists(Path.Combine(vrPlugins, "KKS_CharaStudioVR.dll"))) AddIfExists(LaunchTarget.StudioVr, StudioExe, VrArgument);
            AddIfExists(LaunchTarget.OfficialVr, SunshineVrExe);
            AddIfExists(LaunchTarget.VrTheater, VrTheaterExe);
        }
        else if (game == ModGame.Koikatsu)
        {
            if (File.Exists(Exe(KoikatsuExe))) AddIfExists(LaunchTarget.Game, KoikatsuExe);
            else AddIfExists(LaunchTarget.Game, KoikatsuPartyExe);
            AddIfExists(LaunchTarget.Studio, StudioExe);
            AddIfExists(LaunchTarget.GameVr, KoikatsuVrExe);
        }

        return new GameInstallInfo(
            folder,
            game,
            options,
            HasBepInEx: Directory.Exists(Path.Combine(folder, "BepInEx")),
            // The repack's own kkman.txt first, as IllusionLaunchers does; else a search.
            KKManagerPath: LauncherCustomization.KKManagerFromConfig(folder) ?? FindKKManager(folder),
            tooLong);
    }

    // IllusionLaunchers searches the whole tree; two levels is where repacks put it,
    // and a full walk of a game folder with tens of thousands of mods is not cheap.
    private static string? FindKKManager(string folder)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
            return Directory.EnumerateFiles(folder, KKManagerExe, options).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
