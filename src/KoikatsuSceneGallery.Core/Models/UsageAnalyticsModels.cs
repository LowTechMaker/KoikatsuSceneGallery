namespace KoikatsuSceneGallery.Models;

/// <summary>Time window over which usage records are aggregated.</summary>
public enum UsageAnalyticsTimeRange
{
    AllTime,
    Last7Days,
    Last30Days,
    Last90Days,
}

/// <summary>Card kind scope for usage analytics.</summary>
public enum UsageAnalyticsCardKind
{
    All,
    Scene,
    Character,
    Coordinate,
}

/// <summary>Origin surface filter for usage analytics.</summary>
public enum UsageAnalyticsSource
{
    All,
    App,
    Studio,
}

/// <summary>Filter and truncation parameters for <see cref="Services.UsageAnalyticsAggregator"/>.</summary>
public sealed record UsageAnalyticsQuery(
    UsageAnalyticsTimeRange Range,
    UsageAnalyticsCardKind Kind,
    UsageAnalyticsSource Source,
    bool IncludeHidden = false,
    int TopTagLimit = 50,
    int TopAuthorLimit = 50,
    int TopCardLimit = 20);

/// <summary>One tag attached to a card snapshot, scoped by its platform plugin.</summary>
public sealed record AnalyticsTagRef(string ProviderId, string Name, string? TranslatedName);

/// <summary>Point-in-time snapshot of a library card used for offline usage aggregation.</summary>
public sealed record AnalyticsCardSnapshot(
    string FilePath,
    UsageAnalyticsCardKind Kind,
    string Title,
    string? ProviderId,
    string? AuthorId,
    string? AuthorName,
    IReadOnlyList<AnalyticsTagRef> Tags,
    int StateUseCount,
    DateTimeOffset? StateLastUsedAt,
    bool Liked,
    bool Hidden);

/// <summary>Aggregated usage statistics for one tag on one platform.</summary>
public sealed record TagUsageStat(
    string ProviderId,
    string RawName,
    string DisplayName,
    int UseCount,
    int AppUseCount,
    int StudioUseCount,
    int UsedCardCount,
    int LibraryCardCount,
    int LikedCardCount,
    DateTimeOffset? LastUsedAt,
    double ShareOfMax,
    double ShareOfUses,
    IReadOnlyList<string> CardPaths);

/// <summary>Aggregated usage statistics for one author on one platform.</summary>
public sealed record AuthorUsageStat(
    string ProviderId,
    string AuthorId,
    string DisplayName,
    int UseCount,
    int AppUseCount,
    int StudioUseCount,
    int UsedCardCount,
    int LibraryCardCount,
    int LikedCardCount,
    DateTimeOffset? LastUsedAt,
    double ShareOfMax,
    double ShareOfUses,
    IReadOnlyList<string> TopTags,
    IReadOnlyList<string> CardPaths);

/// <summary>Aggregated usage statistics for a single library card.</summary>
public sealed record CardUsageStat(
    string FilePath,
    UsageAnalyticsCardKind Kind,
    string Title,
    string? ProviderId,
    string? AuthorId,
    string? AuthorName,
    int UseCount,
    int AppUseCount,
    int StudioUseCount,
    DateTimeOffset? LastUsedAt,
    bool Liked,
    double ShareOfMax);

/// <summary>Complete ranked usage analytics report.</summary>
public sealed record UsageAnalyticsReport(
    int TotalUses,
    int AppUses,
    int StudioUses,
    int UnattributedUses,
    int UniqueCardsUsed,
    int UniqueAuthorsUsed,
    int UniqueTagsUsed,
    IReadOnlyList<TagUsageStat> TopTags,
    IReadOnlyList<AuthorUsageStat> TopAuthors,
    IReadOnlyList<CardUsageStat> TopCards);
