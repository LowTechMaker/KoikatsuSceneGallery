using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery.Controls;

public sealed partial class LibraryBrowser
{
    private readonly ViewportScrollGate _scrollGate = new();
    private DispatcherQueueTimer _scrollSettle = null!;
    private ScrollViewer? _scrollViewer;
    private IDisposable? _prefetchPauseLease;
    private double? _savedScrollOffset;
    private CancellationTokenSource? _prewarmCts;
    private HashSet<string>? _prewarmBatchKeys;

    private void InitScrollTracking()
    {
        _scrollSettle = DispatcherQueue.CreateTimer();
        _scrollSettle.Interval = AppTiming.ScrollSettleDebounce;
        _scrollSettle.IsRepeating = false;
        _scrollSettle.Tick += (_, _) => OnScrollSettled();
    }

    private void AttachScrollViewer()
    {
        var viewer = VisualTreeSearch.FindDescendant<ScrollViewer>(GalleryGrid);
        if (ReferenceEquals(viewer, _scrollViewer))
            return;

        DetachScrollViewer();
        _scrollViewer = viewer;
        if (_scrollViewer is not null)
            _scrollViewer.ViewChanged += ScrollViewer_ViewChanged;
    }

    private void DetachScrollViewer()
    {
        if (_scrollViewer is null)
            return;

        _scrollViewer.ViewChanged -= ScrollViewer_ViewChanged;
        _scrollViewer = null;
    }

    private void BeginProgrammaticScroll(double? targetOffset = null)
    {
        _scrollSettle.Stop();
        ReleasePrefetchPause();
        _scrollGate.BeginProgrammaticScroll(targetOffset, Environment.TickCount64);
    }

    private void ScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_active || _scrollViewer is null)
            return;

        var observation = _scrollGate.OnViewChanged(
            _scrollViewer.VerticalOffset,
            _scrollViewer.ViewportHeight,
            e.IsIntermediate,
            Environment.TickCount64,
            _scrollViewer.ScrollableHeight);

        if (observation.ShouldRequestVisibleImmediately)
        {
            _scrollSettle.Stop();
            ReleasePrefetchPause();
            RequestVisible();
            return;
        }

        if (observation.IsScrolling)
            AcquirePrefetchPause();

        if (observation.IsLargeJump)
        {
            CancelViewportPrewarm();
            _adapter?.ViewModel.CancelQueuedThumbnailRequests();
        }

        if (observation.ShouldArmSettleTimer)
        {
            _scrollSettle.Stop();
            _scrollSettle.Start();
        }
    }

    private void OnScrollSettled()
    {
        _scrollSettle.Stop();
        ReleasePrefetchPause();
        if (!_active)
            return;

        _scrollGate.OnSettled();
        RequestVisible();
    }

    private void AcquirePrefetchPause()
    {
        if (_prefetchPauseLease is null && _adapter is { } adapter)
            _prefetchPauseLease = adapter.ViewModel.PauseThumbnailPrefetch();
    }

    private void ReleasePrefetchPause()
        => Interlocked.Exchange(ref _prefetchPauseLease, null)?.Dispose();

    private void CancelViewportPrewarm()
    {
        _prewarmBatchKeys = null;
        var cts = Interlocked.Exchange(ref _prewarmCts, null);
        if (cts is null)
            return;

        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    private void ResetScrollTracking(bool detach)
    {
        _scrollSettle.Stop();
        ReleasePrefetchPause();
        CancelViewportPrewarm();
        _scrollGate.Reset();
        if (detach)
            DetachScrollViewer();
    }

    private bool TryApplyCachedEntryThumbnails(GalleryEntry entry)
    {
        if (_adapter is null)
            return false;

        var ready = _adapter.TryApplyCachedThumbnail(entry.Card);
        if (entry.IsGroup)
        {
            ready &= _adapter.TryApplyCachedThumbnail(entry.SecondCard);
            if (entry.HasThirdLayer)
                ready &= _adapter.TryApplyCachedThumbnail(entry.ThirdCard);
        }

        return ready;
    }

    private void RequestEntryThumbnails(GalleryEntry entry, ThumbnailWorkPriority priority)
    {
        if (_adapter is null)
            return;

        _adapter.RequestThumbnail(entry.Card, priority);
        if (entry.IsGroup)
        {
            _adapter.RequestThumbnail(entry.SecondCard, priority);
            if (entry.HasThirdLayer)
                _adapter.RequestThumbnail(entry.ThirdCard, priority);
        }
    }

    private void ReleaseEntryThumbnails(GalleryEntry entry)
    {
        if (_adapter is null)
            return;

        _adapter.Thumbnail(entry.Card, release: true);
        if (entry.IsGroup)
        {
            _adapter.Thumbnail(entry.SecondCard, release: true);
            if (entry.HasThirdLayer)
                _adapter.Thumbnail(entry.ThirdCard, release: true);
        }
    }

    private (int First, int Last) ResolveVisibleRange(double? targetOffset = null)
    {
        if (_items.Count == 0)
            return (-1, -1);

        var panel = GalleryGrid.ItemsPanelRoot as ItemsWrapGrid;
        var usePanelIndices = panel is not null
            && panel.FirstVisibleIndex >= 0
            && panel.LastVisibleIndex >= panel.FirstVisibleIndex
            && (targetOffset is null
                || (_scrollViewer is not null && Math.Abs(_scrollViewer.VerticalOffset - targetOffset.Value) <= 1.0));

        if (usePanelIndices)
        {
            var first = Math.Clamp(panel!.FirstVisibleIndex, 0, _items.Count - 1);
            var last = Math.Clamp(panel.LastVisibleIndex, first, _items.Count - 1);
            return (first, last);
        }

        var offset = targetOffset ?? _scrollViewer?.VerticalOffset ?? 0;
        var viewportHeight = _scrollViewer is { ViewportHeight: > 0 } sv ? sv.ViewportHeight : GalleryGrid.ActualHeight;
        var viewportWidth = panel is { ActualWidth: > 0 } ? panel.ActualWidth : GalleryGrid.ActualWidth;
        var itemWidth = panel is { ItemWidth: > 0 } && !double.IsNaN(panel.ItemWidth)
            ? panel.ItemWidth
            : _layout?.EstimatedTileWidth ?? _settings.ThumbnailSize.ToPixels();
        var itemHeight = panel is { ItemHeight: > 0 } && !double.IsNaN(panel.ItemHeight)
            ? panel.ItemHeight
            : _layout?.EstimatedTileHeight ?? itemWidth;

        return ViewportRangeEstimator.EstimateVisibleRange(
            offset, viewportHeight, viewportWidth, itemWidth, itemHeight, _items.Count);
    }

    private static void AddPrewarmCandidate(
        CardBase card,
        int decodePixelWidth,
        ThumbnailBitmapCache? bitmapCache,
        ref List<(Uri Uri, int DecodePixelWidth)>? items)
    {
        if (bitmapCache is null || card.ThumbnailUri is not { IsFile: true } uri)
            return;

        if (bitmapCache.Contains(uri, decodePixelWidth))
            return;

        items ??= [];
        items.Add((uri, decodePixelWidth));
    }

    private static string PrewarmBatchKey(Uri uri, int decodePixelWidth)
        => $"{decodePixelWidth}|{uri.LocalPath}";

    private void StartViewportPrewarm(List<(Uri Uri, int DecodePixelWidth)>? items)
    {
        if (items is null || items.Count == 0)
            return;

        var cache = App.Services.GetService<ThumbnailBitmapCache>();
        if (cache is null)
            return;

        if (_prewarmCts is { IsCancellationRequested: false }
            && _prewarmBatchKeys is { } activeKeys
            && items.All(item => activeKeys.Contains(PrewarmBatchKey(item.Uri, item.DecodePixelWidth))))
        {
            return;
        }

        CancelViewportPrewarm();
        var batchKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (uri, decodePixelWidth) in items)
            batchKeys.Add(PrewarmBatchKey(uri, decodePixelWidth));
        _prewarmBatchKeys = batchKeys;

        var cts = new CancellationTokenSource();
        _prewarmCts = cts;
        cache.PrewarmDiskCached(items, cts.Token);
    }

    private void PrewarmVisibleThumbnails(double? targetOffset = null)
    {
        if (!_active || _adapter is null)
            return;

        var (first, last) = ResolveVisibleRange(targetOffset);
        if (last < first || first < 0)
            return;

        var bitmapCache = App.Services.GetService<ThumbnailBitmapCache>();
        if (bitmapCache is null)
            return;

        List<(Uri Uri, int DecodePixelWidth)>? prewarmItems = null;
        for (var i = first; i <= last; i++)
        {
            var entry = _items[i];
            TryApplyCachedEntryThumbnails(entry);
            AddPrewarmCandidate(entry.Card, UiMetrics.ThumbnailDecodeWidth, bitmapCache, ref prewarmItems);
            if (entry.IsGroup)
            {
                AddPrewarmCandidate(entry.SecondCard, UiMetrics.StackThumbnailDecodeWidth, bitmapCache, ref prewarmItems);
                if (entry.HasThirdLayer)
                    AddPrewarmCandidate(entry.ThirdCard, UiMetrics.StackThumbnailDecodeWidth, bitmapCache, ref prewarmItems);
            }
        }

        StartViewportPrewarm(prewarmItems);
    }

    private void RequestVisible(double? targetOffset = null)
    {
        if (!_active || _adapter is null || _scrollGate.IsScrolling)
            return;

        AttachScrollViewer();

        var (first, last) = ResolveVisibleRange(targetOffset);
        if (last < first || first < 0)
            return;

        var bitmapCache = App.Services.GetService<ThumbnailBitmapCache>();
        List<(Uri Uri, int DecodePixelWidth)>? prewarmItems = null;
        List<CardBase>? missing = null;
        for (var i = first; i <= last; i++)
        {
            var entry = _items[i];
            var ready = TryApplyCachedEntryThumbnails(entry);
            AddPrewarmCandidate(entry.Card, UiMetrics.ThumbnailDecodeWidth, bitmapCache, ref prewarmItems);
            if (entry.IsGroup)
            {
                AddPrewarmCandidate(entry.SecondCard, UiMetrics.StackThumbnailDecodeWidth, bitmapCache, ref prewarmItems);
                if (entry.HasThirdLayer)
                    AddPrewarmCandidate(entry.ThirdCard, UiMetrics.StackThumbnailDecodeWidth, bitmapCache, ref prewarmItems);
            }

            if (ready)
                continue;

            missing ??= [];
            if (!entry.Card.HasThumbnail)
                missing.Add(entry.Card);
            if (entry.IsGroup)
            {
                if (!entry.SecondCard.HasThumbnail)
                    missing.Add(entry.SecondCard);
                if (entry.HasThirdLayer && !entry.ThirdCard.HasThumbnail)
                    missing.Add(entry.ThirdCard);
            }
        }

        StartViewportPrewarm(prewarmItems);

        if (missing is null || missing.Count == 0)
            return;

        foreach (var card in ThumbnailDiskOrder.OrderByFilePath(missing, static c => c.FilePath))
            _adapter.RequestThumbnail(card, ThumbnailWorkPriority.Visible);
    }
}
