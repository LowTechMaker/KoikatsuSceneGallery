namespace KoikatsuSceneGallery.Helpers;

/// <summary>What kind of facet a library-wide filter narrows the grid by.</summary>
public enum LibraryFacetKind
{
    Author,
    Tag,
}

/// <summary>One selectable author or tag in the library search dropdown.</summary>
public sealed record LibraryFacetEntry(
    LibraryFacetKind Kind,
    string Key,
    string Label,
    string? RawName,
    int Count);

/// <summary>
/// Pure builder and filter for the library search box's author/tag dropdown.
/// </summary>
public static class FacetIndex
{
    /// <summary>
    /// Groups author occurrences by key, counts them, and sorts A–Z by display name.
    /// </summary>
    public static IReadOnlyList<LibraryFacetEntry> BuildAuthors(IEnumerable<(string Key, string Name)> authors)
    {
        var counts = new Dictionary<string, (string Name, int Count)>(StringComparer.Ordinal);
        foreach (var (key, name) in authors)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(name))
                continue;

            if (counts.TryGetValue(key, out var existing))
                counts[key] = (existing.Name, existing.Count + 1);
            else
                counts[key] = (name.Trim(), 1);
        }

        return counts
            .Select(pair => new LibraryFacetEntry(
                LibraryFacetKind.Author,
                pair.Key,
                pair.Value.Name,
                RawName: null,
                pair.Value.Count))
            .OrderBy(entry => entry.Label, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Builds A–Z tag entries from <see cref="TagCloudEntry"/> items, merging duplicate raw names
    /// across providers and keeping the raw tag name for secondary search matching.
    /// </summary>
    public static IReadOnlyList<LibraryFacetEntry> BuildTags(
        IEnumerable<TagCloudEntry> entries,
        Func<TagCloudEntry, string>? resolveLabel = null)
    {
        var merged = new Dictionary<string, (string Label, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name) || entry.Count <= 0)
                continue;

            var label = resolveLabel is not null ? resolveLabel(entry) : entry.Display;
            if (string.IsNullOrWhiteSpace(label))
                label = entry.Name;

            if (merged.TryGetValue(entry.Name, out var existing))
            {
                var bestLabel = string.Equals(existing.Label, entry.Name, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(label, entry.Name, StringComparison.OrdinalIgnoreCase)
                    ? label
                    : existing.Label;
                merged[entry.Name] = (bestLabel, existing.Count + entry.Count);
            }
            else
            {
                merged[entry.Name] = (label, entry.Count);
            }
        }

        return merged
            .Select(pair => new LibraryFacetEntry(
                LibraryFacetKind.Tag,
                pair.Key,
                pair.Value.Label,
                string.Equals(pair.Value.Label, pair.Key, StringComparison.OrdinalIgnoreCase) ? null : pair.Key,
                pair.Value.Count))
            .OrderBy(entry => entry.Label, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Narrows <paramref name="entries"/> by substring match against <see cref="LibraryFacetEntry.Label"/>
    /// or <see cref="LibraryFacetEntry.RawName"/>.
    /// </summary>
    public static IReadOnlyList<LibraryFacetEntry> Filter(IReadOnlyList<LibraryFacetEntry> entries, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return entries;

        var term = query.Trim();
        return entries
            .Where(entry =>
                entry.Label.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                || (entry.RawName is not null && entry.RawName.Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .ToArray();
    }
}
