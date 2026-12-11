using System.Text.Json;
using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.IntegrationTests;

public sealed class SceneCardCachePersistenceTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("null", true)]
    [InlineData("{", false)]
    public void MissingAndNullFilesRetryButHandledReadErrorsRemainFinal(string? initialJson, bool reloads)
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new SceneCardCacheService(writer, writer.CachePath, writer.Create);
        var entry = new CachedCardEntry("read.png", 1, 2, 3, 4, null);
        try
        {
            if (initialJson is not null) File.WriteAllText(writer.CachePath, initialJson);
            Assert.Empty(cache.LoadAll());
            File.WriteAllText(writer.CachePath, JsonSerializer.Serialize(
                new Dictionary<string, CachedCardEntry> { [entry.FilePath] = entry }));
            if (reloads) Assert.Equal(entry, Assert.Single(cache.LoadAll()).Value);
            else Assert.Empty(cache.LoadAll());
        }
        finally { File.Delete(writer.CachePath); }
    }

    [Fact]
    public async Task ShutdownRejectsLateScanWatcherAndThumbnailWrites()
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new SceneCardCacheService(writer, writer.CachePath, writer.Create);
        var original = new CachedCardEntry("original.png", 1, 2, 3, 4, "original.jpg");
        cache.Add(original);
        await cache.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
        cache.UpdateAll(new Dictionary<string, CachedCardEntry>());
        cache.Add(new("late.png", 5, 6, 7, 8, null));
        cache.SetThumbnailPath(original.FilePath, "late.jpg");
        cache.Remove(original.FilePath);
        cache.Dispose();
        Assert.Equal(original, Assert.Single(cache.LoadAll()).Value);
        Assert.Equal(original, Assert.Single(
            JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(writer.Json!)!).Value);
        Assert.False(writer.Persistence.IsDirty);
    }

    [Fact]
    public void SharedPersistencePreservesCaseInsensitiveMutationsAndEntrySchema()
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new SceneCardCacheService(writer, writer.CachePath, writer.Create);
        var entry = new CachedCardEntry("Card.PNG", 10, 100, 200, 300, null);
        cache.Add(entry);
        cache.SetThumbnailPath("card.png", "thumb.jpg");
        Assert.Equal("thumb.jpg", cache.LoadAll()["CARD.PNG"].ThumbnailPath);
        writer.Persistence.Flush();
        var saved = JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(writer.Json!)!;
        Assert.Equal(entry with { ThumbnailPath = "thumb.jpg" }, Assert.Single(saved).Value);

        cache.Remove("cArD.PnG");
        writer.Persistence.Flush();
        Assert.Empty(JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(writer.Json!)!);
        cache.UpdateAll(new Dictionary<string, CachedCardEntry> { [entry.FilePath] = entry });
        cache.Dispose();
        Assert.Single(JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(writer.Json!)!);
        Assert.False(writer.Persistence.IsDirty);
    }

    [Fact]
    public void FailedWriteRetriesAndMutationDuringSnapshotRequiresAnotherSave()
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new SceneCardCacheService(writer, writer.CachePath, writer.Create);
        cache.Add(new("first.png", 1, 1, 1, 1, null));
        writer.FailWrite = true;
        writer.Persistence.Flush();
        Assert.True(writer.Persistence.IsDirty);
        Assert.Equal(TimeSpan.FromSeconds(5), writer.Persistence.RetryDelay);
        Assert.Contains("SceneCardCache.Flush", writer.Errors);
        writer.FailWrite = false;
        writer.AfterSerialize = () => cache.Add(new("second.png", 2, 2, 2, 2, null));
        writer.Persistence.Flush();
        Assert.True(writer.Persistence.IsDirty);
        Assert.Single(JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(writer.Json!)!);
        writer.AfterSerialize = null;
        writer.Persistence.Flush();
        Assert.False(writer.Persistence.IsDirty);
        Assert.Equal(TimeSpan.Zero, writer.Persistence.RetryDelay);
        Assert.Equal(2, JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(writer.Json!)!.Count);
    }

    [Fact]
    public void TheCreationTimeIsSavedAndReadBack()
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new SceneCardCacheService(writer, writer.CachePath, writer.Create);
        var created = new DateTime(2026, 11, 15, 9, 30, 0).Ticks;
        cache.Add(new("card.png", 1, 2, 3, 4, null, created));
        writer.Persistence.Flush();
        try
        {
            File.WriteAllBytes(writer.CachePath, writer.Json!);
            using var reloaded = new SceneCardCacheService(writer, writer.CachePath, writer.Create);
            Assert.Equal(created, Assert.Single(reloaded.LoadAll()).Value.DateCreatedTicks);
        }
        finally { File.Delete(writer.CachePath); }
    }

    [Fact]
    public void ACacheFileWrittenBeforeTheCreationTimeStillLoads()
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new SceneCardCacheService(writer, writer.CachePath, writer.Create);
        try
        {
            // The entry shape every cache file had before DateCreatedTicks.
            File.WriteAllText(writer.CachePath, """
                { "old.png": { "FilePath": "old.png", "FileSize": 1, "DateModifiedTicks": 2,
                               "Width": 3, "Height": 4, "ThumbnailPath": null } }
                """);
            var entry = Assert.Single(cache.LoadAll()).Value;
            Assert.Equal(new CachedCardEntry("old.png", 1, 2, 3, 4, null), entry);
            Assert.Equal(0, entry.DateCreatedTicks);
        }
        finally { File.Delete(writer.CachePath); }
    }

    [Fact]
    public async Task CharacterAndCoordinateCardCachesPersistAndRejectLateWritesAfterStop()
    {
        using var charWriter = new ControlledCachePersistence();
        using var coordWriter = new ControlledCachePersistence();
        using var charCache = new CardCacheService(charWriter, charWriter.CachePath, "CharacterCardCache", charWriter.Create);
        using var coordCache = new CardCacheService(coordWriter, coordWriter.CachePath, "CoordinateCardCache", coordWriter.Create);

        var charEntry = new CachedCardEntry("char.png", 128, 1000, 252, 352, null, 900);
        var coordEntry = new CachedCardEntry("coord.png", 256, 2000, 252, 352, "coord_thumb.jpg", 1800);
        charCache.UpdateAll(new Dictionary<string, CachedCardEntry> { [charEntry.FilePath] = charEntry });
        coordCache.UpdateAll(new Dictionary<string, CachedCardEntry> { [coordEntry.FilePath] = coordEntry });
        charCache.SetThumbnailPath("char.png", "char_thumb.jpg");

        await charCache.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
        await coordCache.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));

        charCache.Add(new("late-char.png", 1, 1, 1, 1, null));
        coordCache.Remove(coordEntry.FilePath);

        Assert.Equal("char_thumb.jpg", Assert.Single(charCache.LoadAll()).Value.ThumbnailPath);
        Assert.Equal(coordEntry, Assert.Single(coordCache.LoadAll()).Value);
        Assert.NotEqual(AppFiles.CharacterCardCache, AppFiles.CoordinateCardCache);
    }

    [Fact]
    public void ThumbnailMadeBeforeItsCardIsCachedIsKeptWhenTheCardArrives()
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new CardCacheService(writer, writer.CachePath, "CardCache", writer.Create);
        try
        {
            // Cold scan: a visible card's thumbnail lands before the scan adds the card.
            cache.SetThumbnailPath("Early.png", "early.jpg");
            Assert.Empty(cache.LoadAll());

            cache.Add(new CachedCardEntry("early.png", 1, 2, 3, 4, null));
            Assert.Equal("early.jpg", Assert.Single(cache.LoadAll()).Value.ThumbnailPath);

            // Through a bulk update too.
            cache.SetThumbnailPath("bulk.png", "bulk.jpg");
            cache.UpdateAll(new Dictionary<string, CachedCardEntry>
            {
                ["bulk.png"] = new("bulk.png", 1, 2, 3, 4, null),
            });
            Assert.Equal("bulk.jpg", Assert.Single(cache.LoadAll()).Value.ThumbnailPath);
            writer.Persistence.Flush();
            var saved = JsonSerializer.Deserialize<Dictionary<string, CachedCardEntry>>(writer.Json!)!;
            Assert.Equal("bulk.jpg", Assert.Single(saved).Value.ThumbnailPath);
        }
        finally { File.Delete(writer.CachePath); }
    }

    [Fact]
    public void PendingThumbnailNeverOverridesAnEntrysOwnPathAndDiesWithTheCard()
    {
        using var writer = new ControlledCachePersistence();
        using var cache = new CardCacheService(writer, writer.CachePath, "CardCache", writer.Create);
        try
        {
            cache.SetThumbnailPath("own.png", "pending.jpg");
            cache.Add(new CachedCardEntry("own.png", 1, 2, 3, 4, "own.jpg"));
            Assert.Equal("own.jpg", Assert.Single(cache.LoadAll()).Value.ThumbnailPath);

            // A card removed before it was cached takes its pending path with it.
            cache.SetThumbnailPath("gone.png", "gone.jpg");
            cache.Remove("gone.png");
            cache.Add(new CachedCardEntry("gone.png", 1, 2, 3, 4, null));
            Assert.Null(cache.LoadAll()["gone.png"].ThumbnailPath);
        }
        finally { File.Delete(writer.CachePath); }
    }
}
