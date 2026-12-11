using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Services;

/// <summary>
/// Pure offline aggregator that ranks the user's most frequently used tags,
/// authors, and cards from <see cref="UsageRecord"/> log entries reconciled
/// with <see cref="CardState"/> counts.
/// </summary>
public static class UsageAnalyticsAggregator
{
    public static UsageAnalyticsReport Build(
        IReadOnlyList<UsageRecord> logEntries,
        IReadOnlyList<AnalyticsCardSnapshot> cards,
        UsageAnalyticsQuery query,
        DateTimeOffset now,
        DateTimeOffset? clearedAt = null,
        Func<string, string, string?, string>? resolveTagLabel = null)
    {
        ArgumentNullException.ThrowIfNull(logEntries);
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(query);

        DateTimeOffset? cutoff = query.Range switch
        {
            UsageAnalyticsTimeRange.Last7Days => now.AddDays(-7),
            UsageAnalyticsTimeRange.Last30Days => now.AddDays(-30),
            UsageAnalyticsTimeRange.Last90Days => now.AddDays(-90),
            _ => null,
        };

        var logByPath = new Dictionary<string, PathLogStats>(PathComparison.Comparer);
        foreach (var entry in logEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.FilePath)) continue;
            if (clearedAt is not null && entry.At <= clearedAt.Value) continue;
            if (cutoff is not null && entry.At < cutoff.Value) continue;

            var isStudio = UsageOperations.IsStudio(entry.Operation);
            if (query.Source == UsageAnalyticsSource.App && isStudio) continue;
            if (query.Source == UsageAnalyticsSource.Studio && !isStudio) continue;

            if (!logByPath.TryGetValue(entry.FilePath, out var stats))
                logByPath[entry.FilePath] = stats = new PathLogStats();

            stats.Count++;
            if (isStudio) stats.StudioCount++;
            else stats.AppCount++;

            if (stats.LatestAt is null || entry.At > stats.LatestAt.Value)
                stats.LatestAt = entry.At;
        }

        var tagAccumulators = new Dictionary<FacetKey, TagAccumulator>(FacetKeyComparer.Instance);
        var authorAccumulators = new Dictionary<FacetKey, AuthorAccumulator>(FacetKeyComparer.Instance);
        var seenPaths = new HashSet<string>(PathComparison.Comparer);
        var eligibleCards = new List<AnalyticsCardSnapshot>(cards.Count);

        foreach (var card in cards)
        {
            if (string.IsNullOrWhiteSpace(card.FilePath)) continue;
            if (!seenPaths.Add(card.FilePath)) continue;
            if (!query.IncludeHidden && card.Hidden) continue;
            if (query.Kind != UsageAnalyticsCardKind.All && card.Kind != query.Kind) continue;

            eligibleCards.Add(card);

            if (!string.IsNullOrWhiteSpace(card.ProviderId) && !string.IsNullOrWhiteSpace(card.AuthorId))
            {
                var authorKey = new FacetKey(card.ProviderId.Trim(), card.AuthorId.Trim());
                if (!authorAccumulators.TryGetValue(authorKey, out var authorAcc))
                {
                    authorAccumulators[authorKey] = authorAcc = new AuthorAccumulator(
                        authorKey.ProviderId,
                        authorKey.Id,
                        NormalizeDisplay(card.AuthorName, authorKey.Id));
                }
                else
                {
                    authorAcc.PreferDisplayName(card.AuthorName);
                }

                authorAcc.LibraryCardCount++;
                if (card.Liked) authorAcc.LikedCardCount++;
            }

            foreach (var tag in DistinctCardTags(card.Tags))
            {
                var tagKey = new FacetKey(tag.ProviderId, tag.RawName);
                if (!tagAccumulators.TryGetValue(tagKey, out var tagAcc))
                {
                    var label = ResolveLabel(tag.ProviderId, tag.RawName, tag.TranslatedName, resolveTagLabel);
                    tagAccumulators[tagKey] = tagAcc = new TagAccumulator(tagKey.ProviderId, tagKey.Id, label);
                }

                tagAcc.LibraryCardCount++;
                if (card.Liked) tagAcc.LikedCardCount++;
            }
        }

        var totalUses = 0;
        var appUses = 0;
        var studioUses = 0;
        var unattributedUses = 0;
        var cardStats = new List<CardUsageStat>();

        foreach (var card in eligibleCards)
        {
            logByPath.TryGetValue(card.FilePath, out var logStats);
            var logCount = logStats?.Count ?? 0;
            var appCount = logStats?.AppCount ?? 0;
            var studioCount = logStats?.StudioCount ?? 0;
            var latestAt = logStats?.LatestAt;

            var unattributed = 0;
            int effectiveUses;
            DateTimeOffset? effectiveLastUsed;

            if (query.Source == UsageAnalyticsSource.All)
            {
                var stateEligible = clearedAt is null
                    || (card.StateLastUsedAt is { } clearedCheck && clearedCheck > clearedAt.Value);
                if (query.Range == UsageAnalyticsTimeRange.AllTime && clearedAt is null)
                {
                    var stateUses = card.StateUseCount > 0
                        ? card.StateUseCount
                        : (card.StateLastUsedAt is not null ? 1 : 0);
                    unattributed = stateEligible && stateUses > logCount ? stateUses - logCount : 0;
                    effectiveUses = logCount + unattributed;
                    effectiveLastUsed = MaxTimestamp(latestAt, stateEligible ? card.StateLastUsedAt : null);
                }
                else if (logCount == 0
                         && stateEligible
                         && card.StateLastUsedAt is { } recentStateAt
                         && (cutoff is null || recentStateAt >= cutoff.Value))
                {
                    unattributed = 1;
                    effectiveUses = 1;
                    effectiveLastUsed = recentStateAt;
                }
                else
                {
                    effectiveUses = logCount;
                    effectiveLastUsed = latestAt;
                }
            }
            else
            {
                effectiveUses = logCount;
                effectiveLastUsed = latestAt;
            }

            if (effectiveUses <= 0) continue;

            totalUses += effectiveUses;
            appUses += appCount;
            studioUses += studioCount;
            unattributedUses += unattributed;

            cardStats.Add(new CardUsageStat(
                card.FilePath,
                card.Kind,
                card.Title,
                card.ProviderId,
                card.AuthorId,
                card.AuthorName,
                effectiveUses,
                appCount,
                studioCount,
                effectiveLastUsed,
                card.Liked,
                ShareOfMax: 0));

            var resolvedTagLabels = new List<(FacetKey Key, string Label)>();
            foreach (var tag in DistinctCardTags(card.Tags))
            {
                var tagKey = new FacetKey(tag.ProviderId, tag.RawName);
                var tagAcc = tagAccumulators[tagKey];
                tagAcc.UseCount += effectiveUses;
                tagAcc.AppUseCount += appCount;
                tagAcc.StudioUseCount += studioCount;
                tagAcc.UsedCardCount++;
                tagAcc.LastUsedAt = MaxTimestamp(tagAcc.LastUsedAt, effectiveLastUsed);
                tagAcc.CardPaths.Add(card.FilePath);
                resolvedTagLabels.Add((tagKey, tagAcc.DisplayName));
            }

            if (!string.IsNullOrWhiteSpace(card.ProviderId) && !string.IsNullOrWhiteSpace(card.AuthorId))
            {
                var authorKey = new FacetKey(card.ProviderId.Trim(), card.AuthorId.Trim());
                var authorAcc = authorAccumulators[authorKey];
                authorAcc.UseCount += effectiveUses;
                authorAcc.AppUseCount += appCount;
                authorAcc.StudioUseCount += studioCount;
                authorAcc.UsedCardCount++;
                authorAcc.LastUsedAt = MaxTimestamp(authorAcc.LastUsedAt, effectiveLastUsed);
                authorAcc.CardPaths.Add(card.FilePath);
                foreach (var (_, label) in resolvedTagLabels)
                    authorAcc.AddTagWeight(label, effectiveUses);
            }
        }

        var usedTags = tagAccumulators.Values
            .Where(t => t.UseCount > 0)
            .OrderByDescending(t => t.UseCount)
            .ThenByDescending(t => t.UsedCardCount)
            .ThenByDescending(t => t.LastUsedAt ?? DateTimeOffset.MinValue)
            .ThenBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.RawName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.ProviderId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var maxTagUses = usedTags.Count > 0 ? usedTags[0].UseCount : 0;
        var topTags = usedTags
            .Take(Math.Max(0, query.TopTagLimit))
            .Select(t => new TagUsageStat(
                t.ProviderId,
                t.RawName,
                t.DisplayName,
                t.UseCount,
                t.AppUseCount,
                t.StudioUseCount,
                t.UsedCardCount,
                t.LibraryCardCount,
                t.LikedCardCount,
                t.LastUsedAt,
                maxTagUses > 0 ? t.UseCount / (double)maxTagUses : 0d,
                totalUses > 0 ? t.UseCount / (double)totalUses : 0d,
                t.CardPaths))
            .ToList();

        var usedAuthors = authorAccumulators.Values
            .Where(a => a.UseCount > 0)
            .OrderByDescending(a => a.UseCount)
            .ThenByDescending(a => a.UsedCardCount)
            .ThenByDescending(a => a.LastUsedAt ?? DateTimeOffset.MinValue)
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.AuthorId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.ProviderId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var maxAuthorUses = usedAuthors.Count > 0 ? usedAuthors[0].UseCount : 0;
        var topAuthors = usedAuthors
            .Take(Math.Max(0, query.TopAuthorLimit))
            .Select(a => new AuthorUsageStat(
                a.ProviderId,
                a.AuthorId,
                a.DisplayName,
                a.UseCount,
                a.AppUseCount,
                a.StudioUseCount,
                a.UsedCardCount,
                a.LibraryCardCount,
                a.LikedCardCount,
                a.LastUsedAt,
                maxAuthorUses > 0 ? a.UseCount / (double)maxAuthorUses : 0d,
                totalUses > 0 ? a.UseCount / (double)totalUses : 0d,
                a.TopTagNames(3),
                a.CardPaths))
            .ToList();

        var orderedCards = cardStats
            .OrderByDescending(c => c.UseCount)
            .ThenByDescending(c => c.LastUsedAt ?? DateTimeOffset.MinValue)
            .ThenBy(c => c.FilePath, PathComparison.Comparer)
            .Take(Math.Max(0, query.TopCardLimit))
            .ToList();

        var maxCardUses = orderedCards.Count > 0 ? orderedCards[0].UseCount : 0;
        var topCards = orderedCards
            .Select(c => c with { ShareOfMax = maxCardUses > 0 ? c.UseCount / (double)maxCardUses : 0d })
            .ToList();

        return new UsageAnalyticsReport(
            TotalUses: totalUses,
            AppUses: appUses,
            StudioUses: studioUses,
            UnattributedUses: unattributedUses,
            UniqueCardsUsed: cardStats.Count,
            UniqueAuthorsUsed: usedAuthors.Count,
            UniqueTagsUsed: usedTags.Count,
            TopTags: topTags,
            TopAuthors: topAuthors,
            TopCards: topCards);
    }

    private static IEnumerable<(string ProviderId, string RawName, string? TranslatedName)> DistinctCardTags(
        IReadOnlyList<AnalyticsTagRef> tags)
    {
        if (tags.Count == 0) yield break;

        var seen = new HashSet<FacetKey>(FacetKeyComparer.Instance);
        foreach (var tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag.ProviderId) || string.IsNullOrWhiteSpace(tag.Name))
                continue;
            var key = new FacetKey(tag.ProviderId.Trim(), tag.Name.Trim());
            if (seen.Add(key))
                yield return (key.ProviderId, key.Id, tag.TranslatedName);
        }
    }

    private static string ResolveLabel(
        string providerId,
        string rawName,
        string? translatedName,
        Func<string, string, string?, string>? resolveTagLabel)
    {
        var resolved = resolveTagLabel?.Invoke(providerId, rawName, translatedName);
        if (!string.IsNullOrWhiteSpace(resolved))
            return resolved.Trim();
        if (!string.IsNullOrWhiteSpace(translatedName))
            return translatedName.Trim();
        return rawName;
    }

    private static string NormalizeDisplay(string? candidate, string fallback)
        => string.IsNullOrWhiteSpace(candidate) ? fallback : candidate.Trim();

    private static DateTimeOffset? MaxTimestamp(DateTimeOffset? first, DateTimeOffset? second)
    {
        if (first is null) return second;
        if (second is null) return first;
        return first.Value >= second.Value ? first : second;
    }

    private readonly record struct FacetKey(string ProviderId, string Id);

    private sealed class FacetKeyComparer : IEqualityComparer<FacetKey>
    {
        public static FacetKeyComparer Instance { get; } = new();

        public bool Equals(FacetKey x, FacetKey y)
            => string.Equals(x.ProviderId, y.ProviderId, StringComparison.OrdinalIgnoreCase)
               && string.Equals(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(FacetKey obj)
            => HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ProviderId),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Id));
    }

    private sealed class PathLogStats
    {
        public int Count;
        public int AppCount;
        public int StudioCount;
        public DateTimeOffset? LatestAt;
    }

    private sealed class TagAccumulator(string providerId, string rawName, string displayName)
    {
        public string ProviderId { get; } = providerId;
        public string RawName { get; } = rawName;
        public string DisplayName { get; } = displayName;
        public int UseCount;
        public int AppUseCount;
        public int StudioUseCount;
        public int UsedCardCount;
        public int LibraryCardCount;
        public int LikedCardCount;
        public DateTimeOffset? LastUsedAt;
        public List<string> CardPaths { get; } = [];
    }

    private sealed class AuthorAccumulator(string providerId, string authorId, string displayName)
    {
        private readonly Dictionary<string, int> _tagWeights = new(StringComparer.OrdinalIgnoreCase);

        public string ProviderId { get; } = providerId;
        public string AuthorId { get; } = authorId;
        public string DisplayName { get; private set; } = displayName;
        public int UseCount;
        public int AppUseCount;
        public int StudioUseCount;
        public int UsedCardCount;
        public int LibraryCardCount;
        public int LikedCardCount;
        public DateTimeOffset? LastUsedAt;
        public List<string> CardPaths { get; } = [];

        public void PreferDisplayName(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            if (string.Equals(DisplayName, AuthorId, StringComparison.OrdinalIgnoreCase))
                DisplayName = candidate.Trim();
        }

        public void AddTagWeight(string label, int weight)
        {
            _tagWeights.TryGetValue(label, out var current);
            _tagWeights[label] = current + weight;
        }

        public IReadOnlyList<string> TopTagNames(int count)
            => [.. _tagWeights
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Take(count)
                .Select(pair => pair.Key)];
    }
}
