namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Orders disk-backed thumbnail requests by file path to minimize HDD random seek
/// across directories and tracks when dispatching a viewport batch.
/// </summary>
public static class ThumbnailDiskOrder
{
    public static IReadOnlyList<T> OrderByFilePath<T>(
        IEnumerable<T> items,
        Func<T, string> getFilePath)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(getFilePath);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<T>();

        foreach (var item in items)
        {
            var path = getFilePath(item);
            if (string.IsNullOrWhiteSpace(path))
                continue;
            if (seen.Add(path))
                unique.Add(item);
        }

        if (unique.Count == 0)
            return [];

        unique.Sort((left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(getFilePath(left), getFilePath(right)));
        return unique;
    }
}
