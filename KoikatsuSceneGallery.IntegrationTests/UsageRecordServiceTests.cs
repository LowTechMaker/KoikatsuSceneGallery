using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.IntegrationTests;

public class UsageRecordServiceTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "ksg-usage-" + Guid.NewGuid().ToString("N"));

    private string LogPath => Path.Combine(_directory, "usage_log.jsonl");

    public UsageRecordServiceTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private sealed class SilentLogger : IAppLogger
    {
        public List<string> Errors { get; } = [];
        public void LogError(string operation, Exception exception, string? context = null)
            => Errors.Add(operation);
    }

    private const string RemotePath = @"C:\lib\pixiv\987654_p0.png";
    private const string LocalPath = @"C:\lib\Local\my private scene.png";

    private UsageRecordService Create(
        SilentLogger logger,
        DateTimeOffset? clearedAt = null,
        Action<DateTimeOffset?>? onClearedAtChanged = null,
        Func<DateTimeOffset>? now = null)
    {
        var currentClearedAt = clearedAt;
        return new UsageRecordService(
            logger,
            LogPath,
            () => currentClearedAt,
            value =>
            {
                currentClearedAt = value;
                onClearedAtChanged?.Invoke(value);
            },
            now);
    }

    [Fact]
    public async Task AlwaysRecordsRemoteAndLocalCardsWithoutAToggle()
    {
        var service = Create(new SilentLogger());

        service.Record([RemotePath, LocalPath], "Browser.Drag");
        await service.DrainAsync();

        var records = await service.ReadAsync();
        Assert.Equal(2, records.Count);
        Assert.Contains(records, r => r.FilePath == RemotePath && r.OriginUrl == "https://www.pixiv.net/artworks/987654");
        Assert.Contains(records, r => r.FilePath == LocalPath && r.OriginUrl is null);
    }

    [Fact]
    public async Task ADraggedCardIsRecordedWithItsOriginUrl()
    {
        var service = Create(new SilentLogger());

        service.Record([RemotePath], "Browser.Drag");
        await service.DrainAsync();

        var record = Assert.Single(await service.ReadAsync());
        Assert.Equal("Browser.Drag", record.Operation);
        Assert.Equal(RemotePath, record.FilePath);
        Assert.Equal("https://www.pixiv.net/artworks/987654", record.OriginUrl);
    }

    [Fact]
    public async Task ACardWithNoDerivableUrlIsStillRecorded()
    {
        var service = Create(new SilentLogger());

        service.Record([LocalPath], "Browser.Drag");
        await service.DrainAsync();

        Assert.Null(Assert.Single(await service.ReadAsync()).OriginUrl);
    }

    [Fact]
    public async Task BlankPathsAreIgnored()
    {
        var service = Create(new SilentLogger());

        service.Record(["", "   ", null!], "Browser.Drag");
        await service.DrainAsync();

        Assert.Empty(await service.ReadAsync());
    }

    [Fact]
    public async Task EntriesAccumulateAcrossCallsAndComeBackNewestFirst()
    {
        var service = Create(new SilentLogger());

        service.Record([@"C:\lib\a_111111_p0.png"], "Browser.Drag");
        await service.DrainAsync();
        service.Record([@"C:\lib\b_222222_p0.png"], "Detail.CopyFilePath");
        await service.DrainAsync();

        var records = await service.ReadAsync();
        Assert.Equal(2, records.Count);
        Assert.Equal("Detail.CopyFilePath", records[0].Operation);
        Assert.Equal("Browser.Drag", records[1].Operation);
    }

    [Fact]
    public async Task ClearRemovesEverythingAndUpdatesClearedAt()
    {
        var stamp = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(8));
        DateTimeOffset? persistedClearedAt = null;
        var service = Create(
            new SilentLogger(),
            onClearedAtChanged: v => persistedClearedAt = v,
            now: () => stamp);
        service.Record([RemotePath], "Browser.Drag");
        await service.DrainAsync();

        await service.ClearAsync();

        Assert.Empty(await service.ReadAsync());
        Assert.Equal(stamp, service.ClearedAt);
        Assert.Equal(stamp, persistedClearedAt);
    }

    [Fact]
    public async Task RecordedFiresOnceAFlushLands()
    {
        var service = Create(new SilentLogger());
        var fired = 0;
        service.Recorded += () => fired++;

        service.Record([RemotePath], "Browser.Drag");
        await service.DrainAsync();

        Assert.True(fired >= 1);
    }

    [Fact]
    public async Task ATornFinalLineDoesNotLoseTheRestOfTheLog()
    {
        var service = Create(new SilentLogger());
        service.Record([RemotePath], "Browser.Drag");
        await service.DrainAsync();
        await File.AppendAllTextAsync(LogPath, "{\"At\":\"2026-" + Environment.NewLine);

        Assert.Single(await service.ReadAsync());
    }

    [Fact]
    public async Task ReadingBeforeAnythingIsRecordedIsEmptyRatherThanAnError()
    {
        var logger = new SilentLogger();
        var service = Create(logger);

        Assert.Empty(await service.ReadAsync());
        Assert.Empty(logger.Errors);
    }

    [Fact]
    public async Task StopAsyncDrainsPendingRecordsRejectsNewOnesAndAllowsSafeDispose()
    {
        var service = Create(new SilentLogger());
        service.Record([RemotePath], "Browser.Drag");

        var stopTask = service.StopAsync();
        service.Record([LocalPath], "Browser.Drag");

        await stopTask.WaitAsync(TimeSpan.FromSeconds(15));
        service.Dispose();
        service.Dispose();

        var persisted = await Create(new SilentLogger()).ReadAsync();
        var entry = Assert.Single(persisted);
        Assert.Equal(RemotePath, entry.FilePath);
        Assert.Empty(await service.ReadAsync());
    }

    [Fact]
    public async Task TrimIfOversizedReplacesLogAtomicallyWithNoLeftoverTempFiles()
    {
        var stamp = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(8));
        var seedLines = Enumerable.Range(0, UsageLogFormat.MaxEntries + 5)
            .Select(i => UsageLogFormat.Serialize(new UsageRecord(stamp.AddSeconds(i), "Seed", $@"C:\lib\seed_{i}.png", null)));
        await File.WriteAllLinesAsync(LogPath, seedLines);

        using var service = Create(new SilentLogger(), now: () => stamp.AddDays(1));
        service.Record([RemotePath], "Browser.Drag");
        await service.DrainAsync();

        var records = await service.ReadAsync();
        Assert.Equal(UsageLogFormat.MaxEntries, records.Count);
        Assert.Equal(RemotePath, records[0].FilePath);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task OfflineStudioEventWithExplicitTimestampPreservesTimeAndSortsChronologically()
    {
        var now = new DateTimeOffset(2026, 12, 4, 15, 0, 0, TimeSpan.FromHours(8));
        var offlineAt = now.AddHours(-5);
        using var service = Create(new SilentLogger(), now: () => now);

        service.Record([RemotePath], "Browser.Drag");
        await service.DrainAsync();
        service.Record([LocalPath], UsageOperations.StudioUsed, offlineAt);
        await service.DrainAsync();

        var records = await service.ReadAsync();
        Assert.Equal(2, records.Count);
        Assert.Equal(RemotePath, records[0].FilePath);
        Assert.Equal(now, records[0].At);
        Assert.Equal(LocalPath, records[1].FilePath);
        Assert.Equal(UsageOperations.StudioUsed, records[1].Operation);
        Assert.Equal(offlineAt, records[1].At);
    }
}
