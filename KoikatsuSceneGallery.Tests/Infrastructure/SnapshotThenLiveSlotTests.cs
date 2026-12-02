using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

public sealed class SnapshotThenLiveSlotTests
{
    private sealed record Posts(string Source);

    [Fact]
    public void SnapshotFillsAnEmptySlotAndALiveReadReplacesIt()
    {
        var slot = new SnapshotThenLiveSlot<Posts>();
        Assert.False(slot.HasValue);

        Assert.True(slot.TryPublishSnapshot(new("snapshot")));
        Assert.True(slot.TryPublishLive(new("live"), () => true));
        Assert.Equal("live", slot.Value!.Source);
    }

    [Fact]
    public void SnapshotFinishingAfterALiveReadIsRejected()
    {
        var slot = new SnapshotThenLiveSlot<Posts>();
        Assert.True(slot.TryPublishLive(new("live"), () => true));

        Assert.False(slot.TryPublishSnapshot(new("last run's snapshot")));
        Assert.Equal("live", slot.Value!.Source);
    }

    [Fact]
    public void SupersededLiveReadIsRejected()
    {
        var slot = new SnapshotThenLiveSlot<Posts>();
        Assert.True(slot.TryPublishLive(new("newer"), () => true));

        Assert.False(slot.TryPublishLive(new("older"), () => false));
        Assert.Equal("newer", slot.Value!.Source);
    }

    [Fact]
    public async Task RacingSnapshotNeverOverwritesALiveRead()
    {
        for (var round = 0; round < 200; round++)
        {
            var slot = new SnapshotThenLiveSlot<Posts>();
            using var start = new ManualResetEventSlim();
            var snapshot = Task.Run(() => { start.Wait(); return slot.TryPublishSnapshot(new("snapshot")); });
            var live = Task.Run(() => { start.Wait(); return slot.TryPublishLive(new("live"), () => true); });
            start.Set();
            await Task.WhenAll(snapshot, live);

            Assert.True(live.Result);
            // Whichever ran first, the live read is what remains.
            Assert.Equal("live", slot.Value!.Source);
        }
    }
}
