using KoikatsuSceneGallery.Services.ModUpdates;

namespace KoikatsuSceneGallery.Tests.ModUpdates;

public sealed class GameProcessDetectorTests
{
    [Fact]
    public async Task ConcurrentCallsShareASingleInFlightProbe()
    {
        var probeCount = 0;
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var detector = new GameProcessDetector(() =>
        {
            Interlocked.Increment(ref probeCount);
            started.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return ["Koikatu", "CharaStudio"];
        });

        var first = detector.DetectRunningAsync();
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        var others = Enumerable.Range(0, 19)
            .Select(_ => detector.DetectRunningAsync())
            .ToArray();

        release.Set();
        var results = await Task.WhenAll([first, .. others]);

        Assert.Equal(1, Volatile.Read(ref probeCount));
        foreach (var result in results)
            Assert.Equal(new[] { "Koikatu", "CharaStudio" }, result);
    }

    [Fact]
    public async Task SubsequentCallAfterCompletionRunsAFreshProbe()
    {
        var probeCount = 0;
        var detector = new GameProcessDetector(() =>
        {
            var call = Interlocked.Increment(ref probeCount);
            return call == 1 ? ["Koikatu"] : [];
        });

        Assert.Equal(new[] { "Koikatu" }, await detector.DetectRunningAsync());
        Assert.Empty(await detector.DetectRunningAsync());
        Assert.Equal(2, probeCount);
    }

    [Fact]
    public async Task ProbeFailureClearsInFlightStateForNextCall()
    {
        var probeCount = 0;
        var detector = new GameProcessDetector(() =>
        {
            if (Interlocked.Increment(ref probeCount) == 1)
                throw new InvalidOperationException("transient");
            return ["KoikatsuSunshine"];
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => detector.DetectRunningAsync());
        Assert.Equal(new[] { "KoikatsuSunshine" }, await detector.DetectRunningAsync());
        Assert.Equal(2, probeCount);
    }

    [Fact]
    public async Task CancellingOneCallerDoesNotBreakOtherCallersSharingTheProbe()
    {
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var detector = new GameProcessDetector(() =>
        {
            started.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return ["CharaStudio"];
        });

        using var cts = new CancellationTokenSource();
        var cancelledCaller = detector.DetectRunningAsync(cts.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        var otherCaller = detector.DetectRunningAsync();

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledCaller);

        release.Set();
        Assert.Equal(new[] { "CharaStudio" }, await otherCaller);
    }

    [Fact]
    public void FindRunningIgnoresBlankAndNonExistentProcessNames()
    {
        var result = GameProcessDetector.FindRunning([
            "",
            "   ",
            "DefinitelyNotARunningGameProcess_SCG_Test",
            "definitelynotarunninggameprocess_scg_test",
        ]);
        Assert.Empty(result);
    }
}
