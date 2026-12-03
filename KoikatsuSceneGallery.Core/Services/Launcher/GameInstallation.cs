namespace KoikatsuSceneGallery.Services;

/// <summary>Where the launcher page takes its background for an install.</summary>
public enum LauncherBackgroundMode
{
    /// <summary>The install's own picture, else the game's <c>LauncherBG.png</c>, else a plain gradient.</summary>
    Custom,
    /// <summary>
    /// Older <c>launcher.json</c> only: one random scene card. The user wanted the
    /// scene wall rather than a single card (2026-12-02), so this now shows the wall;
    /// kept so files that hold it still load.
    /// </summary>
    RandomScene,
    /// <summary>
    /// A screenshot from the install's screenshot folder (<see cref="GameInstallation.ScreenshotFolder"/>,
    /// else <c>UserData/cap</c>), dealt anew on each visit.
    /// </summary>
    RandomScreenshot,
    /// <summary>
    /// The library's scene cards as a wall (user decision 2026-12-03: one of the
    /// background choices, not a switch over them), on a plain background until the
    /// cards arrive: no <c>LauncherBG.png</c> first.
    /// </summary>
    SceneWall,
}

/// <summary>
/// One game folder the launcher can start: a copy of Koikatsu or Koikatsu Sunshine
/// with its own set of plugins. The user keeps several side by side (one per plugin
/// branch) and switches between them; nothing is moved between folders.
/// </summary>
/// <remarks>
/// Separate from the mod settings on purpose (user decision, 2026-12-01): zipmod
/// installs and the missing-mod check keep reading <c>KoikatsuGameFolder</c> /
/// <c>KoikatsuSunshineGameFolder</c> and are not affected by which install is active.
/// </remarks>
public sealed record GameInstallation
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = string.Empty;
    public ModGame Game { get; init; }
    public string Folder { get; init; } = string.Empty;
    /// <summary>A picture the user chose for this install; null for the default.</summary>
    public string? BackgroundImage { get; init; }
    public LauncherBackgroundMode BackgroundMode { get; init; } = LauncherBackgroundMode.Custom;
    /// <summary>
    /// Older <c>launcher.json</c> only: the scene wall used to be a switch over the
    /// background. <see cref="LauncherStateStore"/> turns it into
    /// <see cref="LauncherBackgroundMode.SceneWall"/> on load; new code never sets it.
    /// </summary>
    public bool SceneWall { get; init; }
    /// <summary>
    /// Where random screenshots are dealt from (user request); null for the game's
    /// <c>UserData/cap</c>.
    /// </summary>
    public string? ScreenshotFolder { get; init; }
    /// <summary>
    /// The scene wall's look (depth, drift, dim). The default is the flat, still wall
    /// older files had, so they load looking as before.
    /// </summary>
    public SceneWallTuning WallTuning { get; init; } = new();
    /// <summary>A character picture the user chose in place of the game's <c>Chara.png</c>; null for the game's.</summary>
    public string? CharaImage { get; init; }
    /// <summary>No character at all, not even the game's <c>Chara.png</c>.</summary>
    public bool HideChara { get; init; }
    /// <summary>
    /// The game's resolution follows its monitor's (user request): set again from
    /// the monitor before every start, so a new monitor or a changed desktop
    /// resolution carries over without opening the settings.
    /// </summary>
    public bool MatchDisplayResolution { get; init; }
    /// <summary>Play time for this install, counted while the launcher waits on the game.</summary>
    public PlayStats Stats { get; init; } = new();
}

/// <summary>What <c>launcher.json</c> holds.</summary>
public sealed record LauncherState
{
    public List<GameInstallation> Installs { get; init; } = [];
    public string? ActiveId { get; init; }
    /// <summary>Hides every VR entry, even where the game has one (user request).</summary>
    public bool HideVr { get; init; }
    /// <summary>Minimises the app while a game it started runs, and brings it back after.</summary>
    public bool MinimizeWhileRunning { get; init; }

    /// <summary>The active install, or the first one when the stored id is gone.</summary>
    public GameInstallation? Active =>
        Installs.FirstOrDefault(install => install.Id == ActiveId) ?? Installs.FirstOrDefault();
}
