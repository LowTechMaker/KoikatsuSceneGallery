using System.Collections.ObjectModel;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Dispatching;

namespace KoikatsuSceneGallery.XamlTestHost;

/// <summary>
/// Cache-only thumbnail requests made while the viewport scrolls: they may resolve
/// an existing cache JPG, must never start source generation, must remember a miss,
/// and must be cancellable by a recycled container.
/// </summary>
internal static class ThumbnailProbeChecks
{
    internal static async Task RunAsync()
    {
        using var scheduler = new ThumbnailPriorityScheduler(capacity: 8, workerCount: 1);
        using var probes = new ThumbnailPriorityScheduler(capacity: 8, workerCount: 2);
        var cached = new CoordinateCard { FilePath = "cached.png" };
        var missing = new CoordinateCard { FilePath = "missing.png" };
        var recycled = new CoordinateCard { FilePath = "recycled.png" };
        var gallery = new TestGallery([cached, missing, recycled], scheduler, probes);
        gallery.Reset();
        try
        {
            gallery.Request(cached, ThumbnailWorkPriority.CachedOnly);
            await WaitUntilAsync(() => cached.HasThumbnail, "cache hit applies the path");
            Require(cached.ThumbnailPath == "cache/cached.png.jpg", "probe path is applied");
            Require(gallery.Generated == 0, "a cache hit never generates");
            Console.WriteLine("PASS: cache-only probe applies an existing cache file");

            gallery.Request(missing, ThumbnailWorkPriority.CachedOnly);
            await WaitUntilAsync(() => gallery.ProbeCount(missing) == 1, "miss is probed once");
            await DrainDispatcherAsync();
            gallery.Request(missing, ThumbnailWorkPriority.CachedOnly);
            await DrainDispatcherAsync();
            Require(gallery.ProbeCount(missing) == 1, "a remembered miss is not probed again");
            Require(gallery.Generated == 0 && !missing.HasThumbnail, "a miss never generates while scrolling");
            gallery.Request(missing, ThumbnailWorkPriority.Visible);
            await WaitUntilAsync(() => missing.HasThumbnail, "settled request generates the miss");
            Require(gallery.Generated == 1, "settled request reads the source once");
            Console.WriteLine("PASS: cache-only miss waits for the settled generation pass");

            gallery.HoldProbes = true;
            gallery.Request(recycled, ThumbnailWorkPriority.CachedOnly);
            await WaitUntilAsync(() => gallery.ProbeCount(recycled) == 1, "held probe started");
            gallery.Release(recycled);
            await WaitUntilAsync(() => gallery.CanceledProbes == 1, "recycle cancels the running probe");
            await DrainDispatcherAsync();
            Require(!recycled.HasThumbnail, "a cancelled probe applies nothing");
            gallery.HoldProbes = false;
            gallery.Request(recycled, ThumbnailWorkPriority.CachedOnly);
            await WaitUntilAsync(() => recycled.HasThumbnail, "a cancelled probe is not a remembered miss");
            Require(gallery.Generated == 1, "recycled probe never generated");
            Console.WriteLine("PASS: recycled container cancels its cache-only probe");
        }
        finally
        {
            gallery.CancelPendingWork();
        }

        await RunSelfHealChecksAsync();
    }

    // A thumbnail file that went away or failed to decode must not leave its card
    // blank for good: the card drops the path, the browser asks again, and the
    // request regenerates instead of answering from the stale path.
    private static async Task RunSelfHealChecksAsync()
    {
        using var scheduler = new ThumbnailPriorityScheduler(capacity: 8, workerCount: 1);
        using var probes = new ThumbnailPriorityScheduler(capacity: 8, workerCount: 1);
        var broken = new CoordinateCard { FilePath = "broken.png" };
        var sameFile = new CoordinateCard { FilePath = "same-file.png" };
        var healthy = new CoordinateCard { FilePath = "healthy.png" };
        var gallery = new TestGallery([broken, sameFile, healthy], scheduler, probes);
        gallery.Reset();
        var invalidated = 0;
        gallery.ThumbnailsInvalidated += () => invalidated++;
        try
        {
            foreach (var card in new[] { broken, sameFile, healthy })
                gallery.Request(card, ThumbnailWorkPriority.Visible);
            await WaitUntilAsync(() => broken.HasThumbnail && sameFile.HasThumbnail && healthy.HasThumbnail,
                "first generation");
            var generatedBefore = gallery.Generated;
            // Two cards on one file (as copies of a card can share a cache key in a test).
            sameFile.ThumbnailPath = broken.ThumbnailPath;

            // A burst from background threads folds into one UI-thread pass.
            var reportedPath = broken.ThumbnailPath!;
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => gallery.FileFailed(reportedPath))));
            await WaitUntilAsync(() => invalidated == 1, "one invalidation for the burst");
            await DrainDispatcherAsync();
            Require(invalidated == 1, "burst folded into one invalidation");
            Require(!broken.HasThumbnail && !sameFile.HasThumbnail, "every card on the failed file drops it");
            Require(healthy.HasThumbnail, "other cards keep their thumbnails");

            gallery.Request(broken, ThumbnailWorkPriority.Visible);
            await WaitUntilAsync(() => broken.HasThumbnail, "failed card regenerates");
            Require(gallery.Generated == generatedBefore + 1, "the request generated instead of reusing the stale path");
            Console.WriteLine("PASS: failed thumbnail file self-heals its cards");

            gallery.CacheInvalidated();
            await DrainDispatcherAsync();
            Require(invalidated == 2, "cache invalidation raises once");
            Require(!broken.HasThumbnail && !healthy.HasThumbnail, "cleared cache drops every card's path");
            gallery.Request(healthy, ThumbnailWorkPriority.Visible);
            await WaitUntilAsync(() => healthy.HasThumbnail, "card regenerates after the cache was cleared");
            Console.WriteLine("PASS: cleared thumbnail cache self-heals its cards");
        }
        finally
        {
            gallery.CancelPendingWork();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string operation)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                throw new InvalidOperationException("Thumbnail probe check timed out: " + operation);
            await Task.Delay(10);
        }
    }

    private static async Task DrainDispatcherAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.GetForCurrentThread().TryEnqueue(() => done.SetResult()))
            throw new InvalidOperationException("Dispatcher barrier rejected");
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void Require(bool value, string operation)
    {
        if (!value) throw new InvalidOperationException("Thumbnail probe check failed: " + operation);
    }

    private sealed class NullLogger : IAppLogger
    {
        public void LogError(string operation, Exception exception, string? path = null) { }
    }

    private sealed class TestGallery(
        ObservableCollection<CoordinateCard> cards,
        ThumbnailPriorityScheduler scheduler,
        ThumbnailPriorityScheduler probes) : GalleryViewModelBase(cards, scheduler, probes)
    {
        private readonly Dictionary<string, int> _probes = new(StringComparer.OrdinalIgnoreCase);
        private int _generated;
        private int _canceledProbes;

        internal volatile bool HoldProbes;
        internal int Generated => Volatile.Read(ref _generated);
        internal int CanceledProbes => Volatile.Read(ref _canceledProbes);

        internal int ProbeCount(CoordinateCard card)
        {
            lock (_probes)
                return _probes.GetValueOrDefault(card.FilePath);
        }

        internal void Reset() => ResetThumbnailState();
        internal void Release(CoordinateCard card) => ReleaseThumbnailRequest(card.FilePath);
        internal void FileFailed(string cachePath) => OnThumbnailFileFailed(cachePath);
        internal void CacheInvalidated() => OnThumbnailCacheInvalidated();

        internal void Request(CoordinateCard card, ThumbnailWorkPriority priority) =>
            RequestThumbnailCore(
                card, priority,
                static _ => null,
                (item, _) =>
                {
                    Interlocked.Increment(ref _generated);
                    return Task.FromResult<string?>("generated/" + item.FilePath + ".jpg");
                },
                new NullLogger(), "ProbeTest",
                probeCachedAsync: ProbeAsync);

        private async Task<string?> ProbeAsync(CoordinateCard card, CancellationToken token)
        {
            lock (_probes)
                _probes[card.FilePath] = _probes.GetValueOrDefault(card.FilePath) + 1;
            if (HoldProbes)
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { Interlocked.Increment(ref _canceledProbes); throw; }
            }

            return card.FilePath == "missing.png" ? null : "cache/" + card.FilePath + ".jpg";
        }

        protected override bool CardPassesFilter(object card) => card is CoordinateCard;
        protected override void ApplyFilter() { }
    }
}
