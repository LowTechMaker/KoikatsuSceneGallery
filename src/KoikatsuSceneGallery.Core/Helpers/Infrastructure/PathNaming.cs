namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// File-name helpers shared by archive extraction and mod installation.
/// </summary>
internal static class PathNaming
{
    /// <summary>
    /// Returns <paramref name="path"/> unchanged when no file exists there,
    /// otherwise appends a numeric suffix starting at 2: <c>stem (2).ext</c>.
    /// </summary>
    public static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var directory = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var n = 2; ; n++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({n}){extension}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
