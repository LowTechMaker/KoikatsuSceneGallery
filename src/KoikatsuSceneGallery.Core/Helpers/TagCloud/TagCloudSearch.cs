namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Cross-platform tag search across full uncapped per-provider tag groups.
/// Ranks exact, prefix, and substring matches while keeping each platform's
/// taxonomy strictly separate.
/// </summary>
internal static class TagCloudSearch
{
    public const int DefaultMaxPerProvider = 80;

    public static IReadOnlyList<TagCloudProviderGroup> Search(
        IReadOnlyList<TagCloudProviderGroup> groups,
        string? query,
        Func<string, TagCloudEntry, string>? labelResolver = null,
        int maxPerProvider = DefaultMaxPerProvider)
    {
        var trimmed = query?.Trim();
        if (string.IsNullOrEmpty(trimmed) || groups.Count == 0 || maxPerProvider <= 0)
            return [];

        var results = new List<TagCloudProviderGroup>(groups.Count);
        foreach (var group in groups)
        {
            if (group.Tags.Count == 0) continue;

            var matched = new List<(int Rank, TagCloudEntry Entry)>();
            foreach (var entry in group.Tags)
            {
                var label = labelResolver?.Invoke(group.ProviderId, entry);
                var rank = MatchRank(entry, label, trimmed);
                if (rank < int.MaxValue)
                    matched.Add((rank, entry));
            }

            if (matched.Count == 0) continue;

            var ordered = matched
                .OrderBy(m => m.Rank)
                .ThenByDescending(m => m.Entry.Count)
                .ThenBy(m => m.Entry.Name, StringComparer.OrdinalIgnoreCase)
                .Take(maxPerProvider)
                .Select(m => m.Entry)
                .ToArray();

            results.Add(new TagCloudProviderGroup(group.ProviderId, ordered));
        }

        return results;
    }

    private static int MatchRank(TagCloudEntry entry, string? label, string query)
    {
        var best = int.MaxValue;
        best = Math.Min(best, CandidateRank(label, query));
        best = Math.Min(best, CandidateRank(entry.Name, query));
        best = Math.Min(best, CandidateRank(entry.TranslatedName, query));
        foreach (var alias in entry.MergedFrom)
            best = Math.Min(best, CandidateRank(alias, query));
        return best;
    }

    private static int CandidateRank(string? candidate, string query)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return int.MaxValue;
        if (string.Equals(candidate, query, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 1;
        if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 2;
        return int.MaxValue;
    }
}
