---
title: "Scroll-time thumbnails: cache-only probe lane vs settle-gated PNG generation"
author: Unknown
date: 2026-12-02
branch: feature/launcher-home
cost: { minutes: 10, tokens: 208113 }
touches:
  - App.xaml.cs
  - Controls/LibraryBrowser.Placeholder.cs
  - Controls/LibraryBrowser.xaml
  - Controls/LibraryBrowser.xaml.cs
  - KoikatsuSceneGallery.Core/Helpers/Infrastructure/AppLimits.cs
  - KoikatsuSceneGallery.IntegrationTests/XamlHost/Program.cs
  - Services/Thumbnails/ThumbnailCacheService.cs
  - Services/Thumbnails/ThumbnailPriorityScheduler.cs
  - ViewModels/CharacterGalleryViewModel.cs
  - ViewModels/CoordinateGalleryViewModel.cs
---

## Decided
- ThumbnailCacheIndex only knows paths verified in this process run; on a fresh start it is empty, so "is it cached?" during scroll must probe disk (small cache JPG), not just the index.
- Added ThumbnailWorkPriority.CachedOnly: a request kind (not a scheduler lane) handled in GalleryViewModelBase.RequestThumbnailCore via ThumbnailCacheService.ProbeCachedPathAsync on a separate ThumbnailPriorityScheduler (AppLimits.ThumbnailCacheProbeWorkers=4, queue 96) owned by App. Never opens source PNGs.
- LibraryBrowser Container_ChangingPhase1 sends CachedOnly while _scrollGate.IsScrolling, Visible otherwise; source-PNG generation stays behind the 140ms settle + path-ordered RequestVisible.
- Probe misses are remembered per cache generation (_thumbnailProbeMisses) so re-realized tiles don't re-probe; cleared on generation change / ResetThumbnailState / successful generation.
- Photo-mode RatingBadge visibility = BadgesOnPicture && Card.ThumbnailUri != null (LibraryBrowser.PictureBadgeVisibility).

## Tried and ruled out
- Marking all files in the cache folder as verified at startup: would skip the JpegCacheFile.IsComplete check the index promises.

## Watch out
- Recycle (ReleaseThumbnailRequest) must cancel both the probe and the generation request; probe CTS disposal is owned by RemoveThumbnailProbe (only when still tracked).
- Never enqueue CachedOnly onto the main scheduler: it would fall into the prefetch lane.
