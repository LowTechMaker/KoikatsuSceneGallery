using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Helpers for filtering and building generic disk card cache snapshots across
/// scene, character, and coordinate libraries without duplicating root/entry logic.
/// </summary>
internal static class CardCacheSnapshot
{
    public static Dictionary<string, CachedCardEntry> FilterByRoots(
        IReadOnlyDictionary<string, CachedCardEntry> cached,
        IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(cached);
        ArgumentNullException.ThrowIfNull(roots);

        var normalizedRoots = roots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => root.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Where(root => root.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedRoots.Length == 0 || cached.Count == 0)
            return new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase);

        var filtered = new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, entry) in cached)
        {
            if (IsUnderAnyRoot(entry.FilePath, normalizedRoots))
                filtered[key] = entry;
        }
        return filtered;
    }

    public static Dictionary<string, CachedCardEntry> BuildEntries<TCard>(
        IEnumerable<TCard> cards,
        Func<TCard, string> filePathOf,
        Func<TCard, long> fileSizeOf,
        Func<TCard, DateTime> dateModifiedOf,
        Func<TCard, int> widthOf,
        Func<TCard, int> heightOf,
        Func<TCard, string?> thumbnailPathOf,
        Func<TCard, DateTime> dateCreatedOf,
        CardScanTracker seen,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(seen);

        var entries = new Dictionary<string, CachedCardEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in cards)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filePath = filePathOf(card);
            var created = dateCreatedOf(card);
            if (created == default)
                created = seen.CreatedOf(filePath) ?? default;

            entries[filePath] = new CachedCardEntry(
                filePath,
                fileSizeOf(card),
                dateModifiedOf(card).Ticks,
                widthOf(card),
                heightOf(card),
                thumbnailPathOf(card),
                created.Ticks);
        }
        return entries;
    }

    private static bool IsUnderAnyRoot(string path, string[] normalizedRoots)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        foreach (var root in normalizedRoots)
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                continue;
            if (path.Length == root.Length
                || path[root.Length] == Path.DirectorySeparatorChar
                || path[root.Length] == Path.AltDirectorySeparatorChar)
            {
                return true;
            }
        }
        return false;
    }
}
