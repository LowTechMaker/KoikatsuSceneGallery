namespace KoikatsuSceneGallery.Services.Mods;

public enum GameFolderStatus
{
    None,
    Missing,
    NotAGameFolder,
}

/// <summary>
/// Validates a configured game root folder off the UI thread.
/// </summary>
public static class GameFolderValidation
{
    public static GameFolderStatus Check(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return GameFolderStatus.None;
        if (!Directory.Exists(folder))
            return GameFolderStatus.Missing;
        if (!Directory.Exists(Path.Combine(folder, "mods")) && !Directory.Exists(Path.Combine(folder, "BepInEx")))
            return GameFolderStatus.NotAGameFolder;
        return GameFolderStatus.None;
    }
}
