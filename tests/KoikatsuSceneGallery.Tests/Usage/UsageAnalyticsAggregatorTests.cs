using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests.Usage;

public sealed class UsageAnalyticsAggregatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 18, 0, 0, TimeSpan.FromHours(8));

    private static AnalyticsCardSnapshot Card(
        string path,
        UsageAnalyticsCardKind kind = UsageAnalyticsCardKind.Scene,
        string? providerId = "pixiv",
        string? authorId = "100",
        string? authorName = "ArtistA",
        IReadOnlyList<AnalyticsTagRef>? tags = null,
        int stateUseCount = 0,
        DateTimeOffset? stateLastUsedAt = null,
        bool liked = false,
        bool hidden = false)
        => new(
            path,
            kind,
            Path.GetFileNameWithoutExtension(path),
            providerId,
            authorId,
            authorName,
            tags ?? [],
            stateUseCount,
            stateLastUsedAt,
            liked,
            hidden);

    private static AnalyticsTagRef Tag(string name, string providerId = "pixiv", string? translated = null)
        => new(providerId, name, translated);

    [Fact]
    public void AggregatesMultiPlatformTagsAndAuthorsAcrossAllCardKinds()
    {
        var cards = new[]
        {
            Card(@"C:\lib\scenes\p1.png", UsageAnalyticsCardKind.Scene, "pixiv", "100", "PixivArt",
                [Tag("swimsuit", "pixiv", "水着"), Tag("beach", "pixiv")]),
            Card(@"C:\lib\chara\b1.png", UsageAnalyticsCardKind.Character, "bepisdb", "user1", "BepisMaker",
                [Tag("casual", "bepisdb")]),
            Card(@"C:\lib\coord\f1.png", UsageAnalyticsCardKind.Coordinate, "fanbox", "999", "FanboxCreator",
                [Tag("uniform", "fanbox")]),
            Card(@"C:\lib\local\l1.png", UsageAnalyticsCardKind.Scene, "local", "local:mine", "My Local",
                []),
        };

        var logs = new[]
        {
            new UsageRecord(Now.AddHours(-3), "Browser.Drag", @"C:\lib\scenes\p1.png", null),
            new UsageRecord(Now.AddHours(-2), UsageOperations.StudioUsed, @"C:\lib\scenes\p1.png", null),
            new UsageRecord(Now.AddHours(-1), UsageOperations.StudioUsed, @"C:\lib\chara\b1.png", null),
            new UsageRecord(Now.AddMinutes(-30), "Detail.CopyFile", @"C:\lib\coord\f1.png", null),
            new UsageRecord(Now.AddMinutes(-10), "Browser.Drag", @"C:\lib\local\l1.png", null),
        };

        var report = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.AllTime, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All),
            Now);

        Assert.Equal(5, report.TotalUses);
        Assert.Equal(3, report.AppUses);
        Assert.Equal(2, report.StudioUses);
        Assert.Equal(0, report.UnattributedUses);
        Assert.Equal(4, report.UniqueCardsUsed);
        Assert.Equal(4, report.UniqueAuthorsUsed);
        Assert.Equal(4, report.UniqueTagsUsed);

        // Both "beach" and "水着" (swimsuit) have 2 uses; deterministic sort orders by DisplayName ("beach" < "水着").
        Assert.Equal("beach", report.TopTags[0].RawName);
        Assert.Equal("swimsuit", report.TopTags[1].RawName);
        Assert.Equal("水着", report.TopTags[1].DisplayName);
        Assert.Equal(2, report.TopTags[1].UseCount);
        Assert.Equal(1, report.TopTags[1].AppUseCount);
        Assert.Equal(1, report.TopTags[1].StudioUseCount);
        Assert.Equal(1.0, report.TopTags[1].ShareOfMax, precision: 6);
        Assert.Equal(0.4, report.TopTags[1].ShareOfUses, precision: 6);

        Assert.Equal("PixivArt", report.TopAuthors[0].DisplayName);
        Assert.Equal(2, report.TopAuthors[0].UseCount);
        Assert.Equal(["beach", "水着"], report.TopAuthors[0].TopTags.OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact]
    public void DeduplicatesRepeatedTagsWithinSameCard()
    {
        var cards = new[]
        {
            Card(@"C:\lib\a.png", tags: [Tag("Touhou", "pixiv"), Tag("touhou", "pixiv"), Tag(" touhou ", "pixiv")]),
        };
        var logs = new[]
        {
            new UsageRecord(Now.AddMinutes(-5), "Browser.Drag", @"C:\lib\a.png", null),
            new UsageRecord(Now.AddMinutes(-1), "Browser.Drag", @"C:\lib\a.png", null),
        };

        var report = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.AllTime, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All),
            Now);

        var tag = Assert.Single(report.TopTags);
        Assert.Equal(2, tag.UseCount);
        Assert.Equal(1, tag.UsedCardCount);
        Assert.Equal(1, tag.LibraryCardCount);
    }

    [Fact]
    public void ReconcilesLegacyCardStateUsesWithoutDoubleCountingLoggedUses()
    {
        var cards = new[]
        {
            // 2 logged uses + 3 unattributed legacy uses = 5 total uses
            Card(@"C:\lib\legacy.png", tags: [Tag("dress")], stateUseCount: 5, stateLastUsedAt: Now.AddDays(-20)),
            // 2 logged uses == 2 state uses => 0 unattributed (no double-count)
            Card(@"C:\lib\synced.png", tags: [Tag("hat")], stateUseCount: 2, stateLastUsedAt: Now.AddDays(-1)),
        };

        var logs = new[]
        {
            new UsageRecord(Now.AddDays(-2), "Browser.Drag", @"C:\lib\legacy.png", null),
            new UsageRecord(Now.AddDays(-1), UsageOperations.StudioUsed, @"C:\lib\legacy.png", null),
            new UsageRecord(Now.AddDays(-2), "Browser.Drag", @"C:\lib\synced.png", null),
            new UsageRecord(Now.AddDays(-1), "Browser.Drag", @"C:\lib\synced.png", null),
        };

        var allTime = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.AllTime, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All),
            Now);

        Assert.Equal(7, allTime.TotalUses);
        Assert.Equal(3, allTime.AppUses);
        Assert.Equal(1, allTime.StudioUses);
        Assert.Equal(3, allTime.UnattributedUses);
        Assert.Equal(5, allTime.TopTags.Single(t => t.RawName == "dress").UseCount);
        Assert.Equal(2, allTime.TopTags.Single(t => t.RawName == "hat").UseCount);

        // Narrow time window must NOT leak all-time StateUseCount into Last7Days.
        var last7Days = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.Last7Days, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All),
            Now);

        Assert.Equal(4, last7Days.TotalUses);
        Assert.Equal(0, last7Days.UnattributedUses);
        Assert.Equal(2, last7Days.TopTags.Single(t => t.RawName == "dress").UseCount);
    }

    [Fact]
    public void FiltersBySourceAndTimeRangeAndClearedAt()
    {
        var clearedAt = Now.AddDays(-10);
        var cards = new[]
        {
            Card(@"C:\lib\a.png", authorId: "a1", authorName: "One", tags: [Tag("tagA")], stateUseCount: 4, stateLastUsedAt: Now.AddDays(-15)),
            Card(@"C:\lib\b.png", authorId: "a2", authorName: "Two", tags: [Tag("tagB")]),
        };

        var logs = new[]
        {
            // At or before clearedAt: ignored
            new UsageRecord(clearedAt, "Browser.Drag", @"C:\lib\a.png", null),
            // 8 days ago: outside Last7Days, inside Last30Days
            new UsageRecord(Now.AddDays(-8), "Browser.Drag", @"C:\lib\a.png", null),
            // 2 days ago in Studio
            new UsageRecord(Now.AddDays(-2), UsageOperations.StudioUsed, @"C:\lib\b.png", null),
            new UsageRecord(Now.AddDays(-1), UsageOperations.StudioUsed, @"C:\lib\b.png", null),
        };

        var studioOnly = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.Last30Days, UsageAnalyticsCardKind.All, UsageAnalyticsSource.Studio),
            Now,
            clearedAt);

        Assert.Equal(2, studioOnly.TotalUses);
        Assert.Equal(0, studioOnly.AppUses);
        Assert.Equal(2, studioOnly.StudioUses);
        Assert.Equal("tagB", Assert.Single(studioOnly.TopTags).RawName);
        Assert.Equal("Two", Assert.Single(studioOnly.TopAuthors).DisplayName);

        var appLast7 = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.Last7Days, UsageAnalyticsCardKind.All, UsageAnalyticsSource.App),
            Now,
            clearedAt);

        Assert.Equal(0, appLast7.TotalUses);
        Assert.Empty(appLast7.TopTags);

        var appLast30 = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.Last30Days, UsageAnalyticsCardKind.All, UsageAnalyticsSource.App),
            Now,
            clearedAt);

        Assert.Equal(1, appLast30.TotalUses);
        Assert.Equal("tagA", Assert.Single(appLast30.TopTags).RawName);
    }

    [Fact]
    public void ExcludesHiddenCardsUnlessRequestedAndAppliesTagLabelResolver()
    {
        var cards = new[]
        {
            Card(@"C:\lib\visible.png", tags: [Tag("kawaii", "pixiv")], hidden: false),
            Card(@"C:\lib\hidden.png", tags: [Tag("secret", "pixiv")], hidden: true),
        };

        var logs = new[]
        {
            new UsageRecord(Now.AddMinutes(-10), "Browser.Drag", @"C:\lib\visible.png", null),
            new UsageRecord(Now.AddMinutes(-5), "Browser.Drag", @"C:\lib\hidden.png", null),
            new UsageRecord(Now.AddMinutes(-1), "Browser.Drag", @"C:\lib\hidden.png", null),
        };

        var excludingHidden = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.AllTime, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All, IncludeHidden: false),
            Now,
            resolveTagLabel: (_, raw, _) => raw == "kawaii" ? "可愛" : raw);

        Assert.Equal(1, excludingHidden.TotalUses);
        var visibleTag = Assert.Single(excludingHidden.TopTags);
        Assert.Equal("可愛", visibleTag.DisplayName);

        var includingHidden = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.AllTime, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All, IncludeHidden: true),
            Now);

        Assert.Equal(3, includingHidden.TotalUses);
        Assert.Equal("secret", includingHidden.TopTags[0].RawName);
    }

    [Fact]
    public void CountsLibraryAndLikedCardsEvenWhenOnlySomeCardsWereUsed()
    {
        var cards = new[]
        {
            Card(@"C:\lib\1.png", authorId: "a1", authorName: "Maker", tags: [Tag("maid")], liked: true),
            Card(@"C:\lib\2.png", authorId: "a1", authorName: "Maker", tags: [Tag("maid")], liked: true),
            Card(@"C:\lib\3.png", authorId: "a1", authorName: "Maker", tags: [Tag("maid")], liked: false),
        };
        var logs = new[]
        {
            new UsageRecord(Now.AddMinutes(-1), "Browser.Drag", @"C:\lib\1.png", null),
        };

        var report = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.AllTime, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All),
            Now);

        var tag = Assert.Single(report.TopTags);
        Assert.Equal(1, tag.UsedCardCount);
        Assert.Equal(3, tag.LibraryCardCount);
        Assert.Equal(2, tag.LikedCardCount);

        var author = Assert.Single(report.TopAuthors);
        Assert.Equal(1, author.UsedCardCount);
        Assert.Equal(3, author.LibraryCardCount);
        Assert.Equal(2, author.LikedCardCount);
    }

    [Fact]
    public void PostClearReuseDoesNotResurrectCumulativePreClearStateUseCount()
    {
        var clearedAt = Now.AddDays(-3);
        var postClearUseAt = Now.AddDays(-1);
        var cards = new[]
        {
            // Used 10 times before clear + 1 time after clear => cumulative StateUseCount is 11.
            Card(@"C:\lib\reused.png", tags: [Tag("dress")], stateUseCount: 11, stateLastUsedAt: postClearUseAt),
            // Used 5 times before clear, never used after clear => ignored.
            Card(@"C:\lib\old.png", tags: [Tag("hat")], stateUseCount: 5, stateLastUsedAt: clearedAt.AddDays(-1)),
        };

        var logs = new[]
        {
            new UsageRecord(postClearUseAt, "Browser.Drag", @"C:\lib\reused.png", null),
        };

        var report = UsageAnalyticsAggregator.Build(
            logs,
            cards,
            new UsageAnalyticsQuery(UsageAnalyticsTimeRange.AllTime, UsageAnalyticsCardKind.All, UsageAnalyticsSource.All),
            Now,
            clearedAt);

        Assert.Equal(1, report.TotalUses);
        Assert.Equal(1, report.AppUses);
        Assert.Equal(0, report.UnattributedUses);
        var tag = Assert.Single(report.TopTags);
        Assert.Equal("dress", tag.RawName);
        Assert.Equal(1, tag.UseCount);
    }
}
