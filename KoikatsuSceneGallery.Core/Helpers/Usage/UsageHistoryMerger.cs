using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Helpers;

/// <summary>
/// Combines the chronological usage log with <c>CardStateStore</c>'s recent
/// timestamps so "Recently played" and "Usage history" share one timeline.
/// </summary>
public static class UsageHistoryMerger
{
    /// <summary>
    /// Merges <paramref name="logEntries"/> with pre-upgrade or otherwise
    /// unlogged <paramref name="cardStateUses"/>, dropping card-state uses at
    /// or before <paramref name="clearedAt"/> and deduplicating uses already
    /// captured by the log within a small clock tolerance.
    /// </summary>
    public static IReadOnlyList<UsageRecord> Merge(
        IReadOnlyList<UsageRecord> logEntries,
        IEnumerable<(string FilePath, DateTimeOffset LastUsedAt)> cardStateUses,
        DateTimeOffset? clearedAt,
        Func<string, string?> resolveOriginUrl)
    {
        var combined = new List<UsageRecord>(logEntries.Count);
        var latestLoggedByPath = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in logEntries)
        {
            combined.Add(entry);
            if (!latestLoggedByPath.TryGetValue(entry.FilePath, out var existing) || entry.At > existing)
                latestLoggedByPath[entry.FilePath] = entry.At;
        }

        foreach (var (filePath, lastUsedAt) in cardStateUses)
        {
            if (string.IsNullOrWhiteSpace(filePath)) continue;
            if (clearedAt is not null && lastUsedAt <= clearedAt.Value) continue;
            if (latestLoggedByPath.TryGetValue(filePath, out var loggedAt)
                && lastUsedAt <= loggedAt.AddSeconds(2))
            {
                continue;
            }

            combined.Add(new UsageRecord(lastUsedAt, "CardState.Recent", filePath, resolveOriginUrl(filePath)));
        }

        combined.Sort((a, b) => b.At.CompareTo(a.At));
        return combined;
    }

    /// <summary>Maps each card path (case-insensitive) to its most recent use timestamp.</summary>
    public static IReadOnlyDictionary<string, DateTimeOffset> LatestUseByPath(IEnumerable<UsageRecord> records)
    {
        var latest = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            if (string.IsNullOrWhiteSpace(record.FilePath)) continue;
            if (!latest.TryGetValue(record.FilePath, out var existing) || record.At > existing)
                latest[record.FilePath] = record.At;
        }
        return latest;
    }

    /// <summary>
    /// Formats entries that have a non-empty <see cref="UsageRecord.OriginUrl"/>
    /// as tab-separated lines for clipboard export.
    /// </summary>
    public static string FormatOriginExport(IEnumerable<UsageRecord> records)
        => string.Join(
            Environment.NewLine,
            records
                .Where(r => !string.IsNullOrWhiteSpace(r.OriginUrl))
                .Select(r => $"{r.At.LocalDateTime:yyyy/MM/dd HH:mm}\t{Path.GetFileName(r.FilePath)}\t{r.OriginUrl}"));
}
