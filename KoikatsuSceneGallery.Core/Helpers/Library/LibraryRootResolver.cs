namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Finds which library root a full path belongs to. Shared by the per-card
/// state and rating stores so both pick the same (deepest) root.
/// </summary>
internal static class LibraryRootResolver
{
    /// <summary>
    /// Returns the deepest root in <paramref name="roots"/> that contains
    /// <paramref name="fullPath"/>, or <see langword="null"/> when the path is
    /// outside every root. Matching is full-path, case-insensitive and
    /// separator-aware, so <c>C:\Lib</c> is not a prefix of <c>C:\Library</c>.
    /// </summary>
    public static string? FindDeepest(IEnumerable<string> roots, string fullPath)
    {
        var path = Path.GetFullPath(fullPath);
        return roots
            .Where(root => path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
                PathComparison.Comparison))
            .MaxBy(root => root.Length);
    }
}
