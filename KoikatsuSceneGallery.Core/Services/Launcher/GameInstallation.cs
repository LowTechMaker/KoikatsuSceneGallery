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
    /// <summary>A screenshot from the install's <c>UserData/cap</c>, dealt anew on each visit.</summary>
    RandomScreenshot,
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
    /// A wall of the library's scene cards in place of the background picture
    /// (user request: its own switch, over whichever background is chosen).
    /// </summary>
    public bool SceneWall { get; init; }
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
