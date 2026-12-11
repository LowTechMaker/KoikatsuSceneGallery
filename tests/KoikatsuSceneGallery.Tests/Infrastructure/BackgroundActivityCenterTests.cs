using KoikatsuSceneGallery.Services;

namespace KoikatsuSceneGallery.Tests;

public sealed class BackgroundActivityCenterTests
{
    [Fact]
    public void BeginReportDisposeTracksLifecycleAndNotifiesListeners()
    {
        var center = new BackgroundActivityCenter();
        var notifications = 0;
        center.Changed += () => notifications++;

        var canceled = false;
        using (var scope = center.Begin("job-1", "Importing", () => canceled = true, "Starting", 0.25))
        {
            var initial = Assert.Single(center.Snapshot());
            Assert.Equal("job-1", initial.Id);
            Assert.Equal("Importing", initial.Title);
            Assert.Equal("Starting", initial.Detail);
            Assert.Equal(0.25, initial.Progress);
            Assert.NotNull(initial.Cancel);

            scope.Report("3 / 10", 0.3);
            var updated = Assert.Single(center.Snapshot());
            Assert.Equal("3 / 10", updated.Detail);
            Assert.Equal(0.3, updated.Progress);

            updated.Cancel!();
            Assert.True(canceled);
        }

        Assert.Empty(center.Snapshot());
        Assert.Equal(3, notifications); // Begin + Report + Dispose
    }

    [Fact]
    public void OverlappingSameIdScopeCannotBeMutatedOrRemovedByOlderScope()
    {
        var center = new BackgroundActivityCenter();

        var first = center.Begin("scan:Scenes", "First scan", detail: "old", progress: 0.1);
        var second = center.Begin("scan:Scenes", "Second scan", detail: "new", progress: 0.5);

        // Stale scope mutations and disposal must be ignored once superseded.
        first.Report("stale", 0.9);
        first.SetTitle("Stale title");
        first.SetCancel(() => { });
        first.Dispose();

        var active = Assert.Single(center.Snapshot());
        Assert.Equal("Second scan", active.Title);
        Assert.Equal("new", active.Detail);
        Assert.Equal(0.5, active.Progress);
        Assert.Null(active.Cancel);

        second.Dispose();
        Assert.Empty(center.Snapshot());
    }

    [Fact]
    public void ProgressIsClampedAndNonFiniteValuesBecomeNull()
    {
        var center = new BackgroundActivityCenter();

        using var scope = center.Begin("clamp", "Clamp", progress: -0.5);
        Assert.Equal(0.0, Assert.Single(center.Snapshot()).Progress);

        scope.Report("over", 1.75);
        Assert.Equal(1.0, Assert.Single(center.Snapshot()).Progress);

        scope.Report("nan", double.NaN);
        Assert.Null(Assert.Single(center.Snapshot()).Progress);

        scope.Report("inf", double.PositiveInfinity);
        Assert.Null(Assert.Single(center.Snapshot()).Progress);
    }

    [Fact]
    public void NoOpUpdatesDoNotFireChangedEvent()
    {
        var center = new BackgroundActivityCenter();
        var notifications = 0;
        center.Changed += () => notifications++;

        Action cancel = () => { };
        using var scope = center.Begin("job", "Title", cancel, "Detail", 0.5);
        Assert.Equal(1, notifications);

        scope.Report("Detail", 0.5);
        scope.SetTitle("Title");
        scope.SetCancel(cancel);
        Assert.Equal(1, notifications);

        scope.SetTitle("New title");
        scope.SetCancel(null);
        Assert.Equal(3, notifications);
        Assert.Null(Assert.Single(center.Snapshot()).Cancel);
        Assert.Equal("New title", Assert.Single(center.Snapshot()).Title);
    }

    [Fact]
    public void DisposeIsIdempotentAndIgnoresSubsequentReports()
    {
        var center = new BackgroundActivityCenter();
        var notifications = 0;
        center.Changed += () => notifications++;

        var scope = center.Begin("job", "Title");
        scope.Dispose();
        scope.Dispose();
        scope.Report("after", 0.5);
        scope.SetTitle("after");
        scope.SetCancel(() => { });

        Assert.Empty(center.Snapshot());
        Assert.Equal(2, notifications); // Begin + first Dispose
    }

    [Fact]
    public void ChangedCallbackCanSafelyReenterCenterWithoutDeadlock()
    {
        var center = new BackgroundActivityCenter();
        IReadOnlyList<BackgroundActivitySnapshot>? seen = null;
        center.Changed += () => seen = center.Snapshot();

        using (var scope = center.Begin("job", "Title"))
        {
            Assert.NotNull(seen);
            Assert.Single(seen!);
            scope.Report("half", 0.5);
            Assert.Equal("half", Assert.Single(seen!).Detail);
        }

        Assert.Empty(seen!);
    }

    [Fact]
    public async Task ConcurrentScopesFromMultipleThreadsRemainConsistent()
    {
        var center = new BackgroundActivityCenter();
        var tasks = Enumerable.Range(0, 32).Select(i => Task.Run(() =>
        {
            using var scope = center.Begin($"job-{i}", $"Title {i}");
            for (var step = 1; step <= 5; step++)
                scope.Report($"step {step}", step / 5.0);
        })).ToArray();

        await Task.WhenAll(tasks);
        Assert.Empty(center.Snapshot());
    }

    [Fact]
    public void NullBackgroundActivityCenterIsSafeNoOp()
    {
        var center = NullBackgroundActivityCenter.Instance;
        using var scope = center.Begin("ignored", "Ignored", () => { }, "detail", 0.5);
        scope.Report("next", 1.0);
        scope.SetTitle("next");
        scope.SetCancel(null);
        Assert.Empty(center.Snapshot());
    }
}
