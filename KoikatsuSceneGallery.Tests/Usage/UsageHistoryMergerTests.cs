using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Tests;

public class UsageHistoryMergerTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void LegacyCardStateUsesBackfillWhenLogIsEmpty()
    {
        var path = @"C:\lib\pixiv\123456_p0.png";
        var merged = UsageHistoryMerger.Merge(
            [],
            [(path, BaseTime)],
            clearedAt: null,
            _ => "https://www.pixiv.net/artworks/123456");

        var item = Assert.Single(merged);
        Assert.Equal("CardState.Recent", item.Operation);
        Assert.Equal(path, item.FilePath);
        Assert.Equal(BaseTime, item.At);
        Assert.Equal("https://www.pixiv.net/artworks/123456", item.OriginUrl);
    }

    [Fact]
    public void CardStateUseWithinToleranceOfLogEntryIsNotDuplicated()
    {
        var path = @"C:\lib\pixiv\123456_p0.png";
        var logged = new UsageRecord(BaseTime, "Browser.Drag", path, "https://www.pixiv.net/artworks/123456");

        var merged = UsageHistoryMerger.Merge(
            [logged],
            [(path, BaseTime.AddSeconds(1.5))],
            clearedAt: null,
            _ => "https://www.pixiv.net/artworks/123456");

        Assert.Equal([logged], merged);
    }

    [Fact]
    public void NewerCardStateUseBeyondToleranceIsIncludedAndSortedNewestFirst()
    {
        var path = @"C:\lib\pixiv\123456_p0.png";
        var olderLog = new UsageRecord(BaseTime, "Browser.Drag", path, "https://www.pixiv.net/artworks/123456");
        var newerUse = BaseTime.AddMinutes(5);

        var merged = UsageHistoryMerger.Merge(
            [olderLog],
            [(path, newerUse)],
            clearedAt: null,
            _ => "https://www.pixiv.net/artworks/123456");

        Assert.Equal(2, merged.Count);
        Assert.Equal(newerUse, merged[0].At);
        Assert.Equal("CardState.Recent", merged[0].Operation);
        Assert.Equal(olderLog, merged[1]);
    }

    [Fact]
    public void ClearedAtFiltersOlderCardStateUsesWhileKeepingPostClearLogEntries()
    {
        var oldPath = @"C:\lib\old.png";
        var newPath = @"C:\lib\new.png";
        var clearedAt = BaseTime;
        var postClearLog = new UsageRecord(BaseTime.AddSeconds(10), "Browser.Drag", newPath, null);

        var merged = UsageHistoryMerger.Merge(
            [postClearLog],
            [(oldPath, BaseTime.AddMinutes(-1)), (oldPath, clearedAt)],
            clearedAt,
            _ => null);

        Assert.Equal([postClearLog], merged);
    }

    [Fact]
    public void LatestUseByPathUsesMaxTimestampCaseInsensitively()
    {
        var records = new[]
        {
            new UsageRecord(BaseTime, "Browser.Drag", @"C:\Lib\Card.png", null),
            new UsageRecord(BaseTime.AddMinutes(10), "Detail.Drag", @"c:\lib\card.png", null),
            new UsageRecord(BaseTime.AddMinutes(3), "Browser.Drag", @"c:\lib\card.png", null),
        };

        var latest = UsageHistoryMerger.LatestUseByPath(records);

        Assert.Single(latest);
        Assert.Equal(BaseTime.AddMinutes(10), latest[@"C:\LIB\CARD.PNG"]);
    }

    [Fact]
    public void FormatOriginExportOmitsEntriesWithoutOriginUrl()
    {
        var t1 = new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.FromHours(8));
        var t2 = new DateTimeOffset(2026, 12, 1, 11, 45, 0, TimeSpan.FromHours(8));
        var records = new[]
        {
            new UsageRecord(t1, "Browser.Drag", @"C:\lib\local.png", null),
            new UsageRecord(t1, "Browser.Drag", @"C:\lib\blank.png", "   "),
            new UsageRecord(t2, "Browser.Drag", @"C:\lib\123_p0.png", "https://www.pixiv.net/artworks/123"),
        };

        var exported = UsageHistoryMerger.FormatOriginExport(records);

        Assert.Equal($"{t2.LocalDateTime:yyyy/MM/dd HH:mm}\t123_p0.png\thttps://www.pixiv.net/artworks/123", exported);
    }
}
