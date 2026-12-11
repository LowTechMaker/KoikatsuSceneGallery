using System.Collections.Concurrent;
using System.Text;
using KoikatsuSceneGallery.Helpers;

namespace KoikatsuSceneGallery.Tests;

/// <summary>
/// Startup performance phase 2: plugins prepared in parallel but committed in id order,
/// the staggered warm-up and its cancellation, and the one read of the config at start-up.
/// </summary>
public sealed class StartupPhase2Tests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    // ------------------------------------------------------------ ordered parallel

    [Fact]
    public async Task ResultsAreCommittedInItemOrderWhateverOrderTheyFinishIn()
    {
        string[] ids = ["a.first", "b.second", "c.third", "d.fourth"];
        var gates = ids.ToDictionary(id => id, _ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously));
        using var allStarted = new CountdownEvent(ids.Length);
        var committed = new List<string>();

        var run = OrderedParallel.RunAsync(
            ids,
            maxParallel: ids.Length,
            (id, _) => { allStarted.Signal(); return gates[id].Task; },
            (id, result) => { lock (committed) committed.Add($"{id}={result}"); });

        Assert.True(allStarted.Wait(Wait));
        // Finish last to first: nothing may be committed before the first is done.
        foreach (var id in ids.Reverse().Take(3)) gates[id].SetResult(id.ToUpperInvariant());
        await Task.Delay(50);
        lock (committed) Assert.Empty(committed);

        gates[ids[0]].SetResult(ids[0].ToUpperInvariant());
        await run.WaitAsync(Wait);
        Assert.Equal(ids.Select(id => $"{id}={id.ToUpperInvariant()}"), committed);
    }

    [Fact]
    public async Task NoMoreThanTheLimitArePreparedAtOnceAndCommitsNeverOverlap()
    {
        var items = Enumerable.Range(0, 12).ToArray();
        var running = 0;
        var peak = 0;
        var committing = 0;
        var overlapped = false;
        var committed = new List<int>();

        await OrderedParallel.RunAsync(
            items,
            maxParallel: 3,
            async (item, _) =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref peak, now);
                await Task.Delay(10 + (item % 4) * 5);
                Interlocked.Decrement(ref running);
                return item * 10;
            },
            (item, result) =>
            {
                if (Interlocked.Increment(ref committing) > 1) overlapped = true;
                committed.Add(result);
                Thread.Sleep(1);
                Interlocked.Decrement(ref committing);
            }).WaitAsync(Wait);

        Assert.InRange(peak, 1, 3);
        Assert.False(overlapped);
        Assert.Equal(items.Select(item => item * 10), committed);
    }

    [Fact]
    public async Task CancellingStartsNothingMoreButCommitsWhatWasStartedThenThrows()
    {
        using var cts = new CancellationTokenSource();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new ConcurrentBag<int>();
        var committed = new List<int>();

        var run = OrderedParallel.RunAsync(
            [0, 1, 2, 3],
            maxParallel: 1,
            (item, _) =>
            {
                started.Add(item);
                firstStarted.TrySetResult();
                return item == 0 ? release.Task : Task.FromResult(item);
            },
            (item, _) => committed.Add(item),
            cts.Token);

        await firstStarted.Task.WaitAsync(Wait);
        cts.Cancel();
        release.SetResult(0);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Wait));
        Assert.Equal(new[] { 0 }, started.Order());
        Assert.Equal(new[] { 0 }, committed);
    }

    [Fact]
    public async Task AFailingItemIsRethrownAfterTheOnesBeforeItAreCommitted()
    {
        var committed = new List<int>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => OrderedParallel.RunAsync(
            [0, 1, 2],
            maxParallel: 1,
            (item, _) => item == 1 ? Task.FromException<int>(new InvalidOperationException("boom")) : Task.FromResult(item),
            (item, _) => committed.Add(item)).WaitAsync(Wait));

        Assert.Equal("boom", error.Message);
        Assert.Equal(new[] { 0 }, committed);
    }

    [Fact]
    public async Task AnEmptyListFinishesAtOnce()
    {
        var committed = 0;
        await OrderedParallel.RunAsync(Array.Empty<int>(), 2, (item, _) => Task.FromResult(item), (_, _) => committed++);
        Assert.Equal(0, committed);
    }

    // ------------------------------------------------------------ staggered warm-up

    [Fact]
    public async Task StepsRunInOrderEachAfterItsPauseAndAFailureDoesNotStopTheRest()
    {
        var log = new List<string>();
        var failures = new List<string>();

        await StaggeredWarmup.RunAsync(
            [
                new("scenes", TimeSpan.Zero, _ => { log.Add("scenes"); return Task.CompletedTask; }),
                new("characters", TimeSpan.FromSeconds(3), _ => { log.Add("characters"); return Task.CompletedTask; }),
                new("broken", TimeSpan.FromSeconds(3), _ => throw new IOException("disk")),
                new("cache", TimeSpan.FromSeconds(5), _ => { log.Add("cache"); return Task.CompletedTask; }),
            ],
            (step, ex) => failures.Add($"{step}:{ex.Message}"),
            CancellationToken.None,
            delay: (pause, _) => { log.Add($"wait {pause.TotalSeconds:0}s"); return Task.CompletedTask; });

        Assert.Equal(new[] { "scenes", "wait 3s", "characters", "wait 3s", "wait 5s", "cache" }, log);
        Assert.Equal(new[] { "broken:disk" }, failures);
    }

    [Fact]
    public async Task ClosingDuringAPauseEndsQuietlyAndRunsNothingMore()
    {
        using var cts = new CancellationTokenSource();
        var ran = new List<string>();
        var failures = 0;
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var warmup = StaggeredWarmup.RunAsync(
            [
                new("scenes", TimeSpan.Zero, _ => { ran.Add("scenes"); return Task.CompletedTask; }),
                new("characters", TimeSpan.FromSeconds(3), _ => { ran.Add("characters"); return Task.CompletedTask; }),
            ],
            (_, _) => failures++,
            cts.Token,
            delay: async (pause, ct) => { paused.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); });

        await paused.Task.WaitAsync(Wait);
        cts.Cancel();
        await warmup.WaitAsync(Wait);   // no exception escapes

        Assert.Equal(new[] { "scenes" }, ran);
        Assert.Equal(0, failures);
    }

    [Fact]
    public async Task AStepCancelledByClosingIsNotReportedAsAFailure()
    {
        using var cts = new CancellationTokenSource();
        var failures = 0;
        var after = false;

        await StaggeredWarmup.RunAsync(
            [
                new("scan", TimeSpan.Zero, ct => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }),
                new("later", TimeSpan.Zero, _ => { after = true; return Task.CompletedTask; }),
            ],
            (_, _) => failures++,
            cts.Token).WaitAsync(Wait);

        Assert.Equal(0, failures);
        Assert.False(after);
    }

    [Fact]
    public async Task AnOperationCancelledNotByClosingIsAFailure()
    {
        var failures = new List<string>();
        await StaggeredWarmup.RunAsync(
            [new("timeout", TimeSpan.Zero, _ => throw new OperationCanceledException()), new("next", TimeSpan.Zero, _ => Task.CompletedTask)],
            (step, _) => failures.Add(step),
            CancellationToken.None);
        Assert.Equal(new[] { "timeout" }, failures);
    }

    // ------------------------------------------------------------ one config read at start-up

    private sealed class TestConfig
    {
        public string Language { get; set; } = "";
        public int Size { get; set; } = 5;
    }

    private static TestConfig ReadWith(string? json, ref int reads)
    {
        var count = 0;
        var config = StartupConfigFile.Read(
            "settings.json",
            () => new TestConfig(),
            (data, language) => data.Language = language,
            readAllBytes: _ => { count++; return json is null ? null : Encoding.UTF8.GetBytes(json); });
        reads = count;
        return config;
    }

    [Fact]
    public void TheConfigAndItsLanguageComeFromOneRead()
    {
        var reads = 0;
        var config = ReadWith("""{ "Language": " zh-Hant ", "Size": 9 }""", ref reads);

        Assert.Equal(1, reads);
        Assert.Equal(9, config.Size);
        Assert.Equal(" zh-Hant ", config.Language);   // as stored; the app trims when it applies it
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("[1, 2]")]
    public void MissingOrCorruptGivesTheDefaultsAndNoLanguage(string? json)
    {
        var reads = 0;
        var config = ReadWith(json, ref reads);

        Assert.True(reads <= 1);
        Assert.Equal(5, config.Size);
        Assert.Equal("", config.Language);
    }

    [Fact]
    public void ASoundFileThatDoesNotFitStillKeepsItsLanguage()
    {
        var reads = 0;
        var config = ReadWith("""{ "Language": "ja-JP", "Size": "big" }""", ref reads);

        Assert.Equal(1, reads);
        Assert.Equal(5, config.Size);
        Assert.Equal("ja-JP", config.Language);
    }

    [Fact]
    public void AnUnreadableFileGivesTheDefaults()
    {
        var config = StartupConfigFile.Read<TestConfig>(
            "settings.json", () => new TestConfig(), (data, language) => data.Language = language,
            readAllBytes: _ => throw new IOException("locked"));
        Assert.Equal(5, config.Size);
    }

    [Fact]
    public void TheStartupConfigIsHandedOverOnceThenLaterReadsGoToTheFile()
    {
        var once = new TakeOnce<TestConfig>();
        Assert.Null(once.Take());

        var config = new TestConfig { Size = 7 };
        once.Set(config);
        Assert.Same(config, once.Take());
        Assert.Null(once.Take());
    }

    [Fact]
    public void LanguageIsOnlyAStringPropertyOfAnObject()
    {
        Assert.Equal("en-US", StartupConfigFile.LanguageFrom(Encoding.UTF8.GetBytes("""{"Language":" en-US "}""")));
        Assert.Equal("", StartupConfigFile.LanguageFrom(Encoding.UTF8.GetBytes("""{"Language":3}""")));
        Assert.Equal("", StartupConfigFile.LanguageFrom(Encoding.UTF8.GetBytes("""["Language"]""")));
        Assert.Equal("", StartupConfigFile.LanguageFrom(Encoding.UTF8.GetBytes("nope")));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value
               && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
