namespace KoikatsuSceneGallery.Services;

/// <summary>What a folder in the launcher's folder menu is, for its label.</summary>
public enum GameFolderKind
{
    Root,
    UserData,
    StudioScenes,
    FemaleCharacters,
    MaleCharacters,
    Screenshots,
    Housing,
    Mods,
    BepInEx,
    Manual,
}

public sealed record GameFolder(GameFolderKind Kind, string Path);

/// <summary>The folders IllusionLaunchers opens, plus mods and BepInEx; only the ones that exist.</summary>
public static class GameFolders
{
    public static IReadOnlyList<GameFolder> List(string gameFolder, ModGame game)
    {
        if (!Directory.Exists(gameFolder)) return [];
        var candidates = new List<GameFolder>
        {
            new(GameFolderKind.Root, gameFolder),
            new(GameFolderKind.UserData, Path.Combine(gameFolder, "UserData")),
            new(GameFolderKind.StudioScenes, Path.Combine(gameFolder, "UserData", "Studio", "scene")),
            new(GameFolderKind.FemaleCharacters, Path.Combine(gameFolder, "UserData", "chara", "female")),
            new(GameFolderKind.MaleCharacters, Path.Combine(gameFolder, "UserData", "chara", "male")),
            new(GameFolderKind.Screenshots, Path.Combine(gameFolder, "UserData", "cap")),
        };
        if (game == ModGame.Koikatsu) candidates.Add(new(GameFolderKind.Housing, Path.Combine(gameFolder, "UserData", "housing")));
        candidates.Add(new(GameFolderKind.Mods, Path.Combine(gameFolder, "mods")));
        candidates.Add(new(GameFolderKind.BepInEx, Path.Combine(gameFolder, "BepInEx")));
        candidates.Add(new(GameFolderKind.Manual, Path.Combine(gameFolder, "manual")));
        return [.. candidates.Where(folder => Directory.Exists(folder.Path))];
    }
}
