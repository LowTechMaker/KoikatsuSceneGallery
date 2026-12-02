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

    private void ScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_active || _scrollViewer is null)
            return;

        var observation = _scrollGate.OnViewChanged(
            _scrollViewer.VerticalOffset,
            _scrollViewer.ViewportHeight,
            e.IsIntermediate,
            Environment.TickCount64);

        if (observation.IsScrolling)
            AcquirePrefetchPause();

        if (observation.IsLargeJump)
            _adapter?.ViewModel.CancelQueuedThumbnailRequests();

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

    private void ResetScrollTracking(bool detach)
    {
        _scrollSettle.Stop();
        ReleasePrefetchPause();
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

    private void RequestVisible()
    {
        if (!_active || _adapter is null || _scrollGate.IsScrolling
            || GalleryGrid.ItemsPanelRoot is not ItemsWrapGrid panel)
        {
            return;
        }

        AttachScrollViewer();

        var first = Math.Max(0, panel.FirstVisibleIndex);
        var last = Math.Min(_items.Count - 1, panel.LastVisibleIndex);
        if (last < first)
            return;

        List<CardBase>? missing = null;
        for (var i = first; i <= last; i++)
        {
            var entry = _items[i];
            if (TryApplyCachedEntryThumbnails(entry))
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

        if (missing is null || missing.Count == 0)
            return;

        foreach (var card in ThumbnailDiskOrder.OrderByFilePath(missing, static c => c.FilePath))
            _adapter.RequestThumbnail(card, ThumbnailWorkPriority.Visible);
    }
}
