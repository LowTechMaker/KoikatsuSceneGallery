---
title: "Gallery tiles: decoded-first reveal and viewport-first lanes"
author: Unknown
date: 2026-12-03
branch: feat/switch-album-loader
cost: { minutes: 10, tokens: 120096 }
touches:
  - Controls/LibraryBrowser.Placeholder.cs
  - Controls/LibraryBrowser.xaml
  - Controls/LibraryBrowser.xaml.cs
  - Controls/ThumbnailReveal.cs
  - KoikatsuSceneGallery.Core/Helpers/Gallery/ViewportThumbnailLane.cs
  - KoikatsuSceneGallery.Core/Helpers/Thumbnails/ThumbnailRevealTracker.cs
  - KoikatsuSceneGallery.Tests/Thumbnails/ThumbnailRevealTrackerTests.cs
  - Controls/SwitchAlbumLoadingIndicator.xaml
  - Controls/SwitchAlbumLoadingIndicator.xaml.cs
  - KoikatsuSceneGallery.Core/Helpers/Visuals/AlbumLoadingMotion.cs
---

## Decided
- The gallery tile's picture border uses the attached behavior Controls/ThumbnailReveal (Source = LibraryBrowser.Thumbnail(...)). The skeleton is the sibling marked ThumbnailReveal.IsPlaceholder="True". The skeleton's visibility follows "decoded" (BitmapImage.PixelWidth > 0), not "ThumbnailUri != null":
  - Decoded: the picture shows at once, with no fade.
  - Pending: the skeleton stays until ImageOpened, then the picture fades in over 140 ms.
  - Animations off: it switches at once.
- The steps live in Core ThumbnailRevealTracker. Every bind and every release bumps the generation, so ImageOpened/ImageFailed from a recycled or unloaded tile is ignored; handlers on the old bitmap are detached when the next picture is bound.
- Viewport first: Container_ChangingPhase1 asks for Visible only when ItemIndex is inside ResolveVisibleRange. The grid's cache rows (CacheLength 1.5) ask for Prefetch, because the Visible lane runs in path order and a buffered tile would otherwise jump ahead of an on-screen one. While scrolling every tile still asks CachedOnly. This is Core ViewportThumbnailPolicy. TryBeginThumbnailRequest already promotes a queued Prefetch to Visible when the same card is requested as Visible later.

## Tried and ruled out
- Hiding the picture with XAML Opacity or Visibility while it decodes: XAML may then not render, and so not decode, the image, so ImageOpened would never come. The picture is hidden and faded on its composition visual only.

## Watch out
- The picture border is bound in phase 0, which removes the old x:Phase="1": a decoded picture must not wait a phase. GetOrCreate is a cache lookup, or a new BitmapImage with async decode.
- Group stack layers (SecondCard and ThirdCard images) do not use ThumbnailReveal.
