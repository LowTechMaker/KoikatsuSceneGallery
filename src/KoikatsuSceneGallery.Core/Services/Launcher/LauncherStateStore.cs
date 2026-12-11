using System.Text.Json;
using System.Text.Json.Serialization;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Keeps the launcher's installs in <c>launcher.json</c>, apart from <c>config.json</c>:
/// the settings save rebuilds the whole config from the view model, and the launcher
/// must not be able to touch the mod folders that live there.
/// </summary>
public sealed class LauncherStateStore(string path) : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    public string Path { get; } = path;

    /// <summary>
    /// The stored state; on the first run (no file yet) one install per game folder the
    /// mod settings already name, so an existing user starts with something to launch.
    /// A corrupt file gives the same seed rather than an empty launcher.
    /// </summary>
    public async Task<LauncherState> LoadAsync(string? koikatsuFolder, string? sunshineFolder, CancellationToken ct = default)
    {
        if (File.Exists(Path))
        {
            try
            {
                await using var stream = File.OpenRead(Path);
                var state = await JsonSerializer.DeserializeAsync<LauncherState>(stream, JsonOptions, ct).ConfigureAwait(false);
                if (state is not null) return Upgrade(state);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
            }
        }
        return Seed(koikatsuFolder, sunshineFolder);
    }

    public async Task SaveAsync(LauncherState state, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            await AtomicJsonFile.WriteAsync(Path, state, JsonOptions, ct).ConfigureAwait(false);
        }
        finally
        {
            try { _gate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _gate.Dispose();
    }

    /// <summary>
    /// Older files kept the scene wall as a switch (<see cref="GameInstallation.SceneWall"/>)
    /// or as the single random card mode; both are now the wall background mode. A
    /// hand-edited <c>"WallTuning": null</c> becomes the default look, and stored
    /// values out of range are brought back into 0 to 1.
    /// </summary>
    public static LauncherState Upgrade(LauncherState state)
    {
        if (!state.Installs.Any(NeedsUpgrade)) return state;
        return state with { Installs = [.. state.Installs.Select(UpgradeInstall)] };

        static bool IsOldWall(GameInstallation install)
            => install.SceneWall || install.BackgroundMode == LauncherBackgroundMode.RandomScene;

        static bool NeedsUpgrade(GameInstallation install)
            => IsOldWall(install) || install.WallTuning is null || install.WallTuning != install.WallTuning.Clamped();

        static GameInstallation UpgradeInstall(GameInstallation install)
        {
            if (IsOldWall(install)) install = install with { BackgroundMode = LauncherBackgroundMode.SceneWall, SceneWall = false };
            return install with { WallTuning = (install.WallTuning ?? new SceneWallTuning()).Clamped() };
        }
    }

    public static LauncherState Seed(string? koikatsuFolder, string? sunshineFolder)
    {
        var installs = new List<GameInstallation>();
        if (!string.IsNullOrWhiteSpace(koikatsuFolder))
            installs.Add(new GameInstallation { Name = "Koikatsu", Game = ModGame.Koikatsu, Folder = koikatsuFolder });
        if (!string.IsNullOrWhiteSpace(sunshineFolder))
            installs.Add(new GameInstallation { Name = "Koikatsu Sunshine", Game = ModGame.KoikatsuSunshine, Folder = sunshineFolder });
        return new LauncherState { Installs = installs, ActiveId = installs.FirstOrDefault()?.Id };
    }
}
