---
title: ViewportThumbnailPolicy tests location and coverage
author: Unknown
date: 2026-12-03
branch: fix/titlebar-dpi-frame
cost: { minutes: 1, tokens: 58598 }
touches:
  - KoikatsuSceneGallery.Tests/Thumbnails/ThumbnailRevealTrackerTests.cs
  - MainWindow.xaml.cs
  - KoikatsuSceneGallery.Tests/Gallery/ViewportThumbnailPolicyTests.cs
  - MainWindow.Frame.cs
---

## Decided
ViewportThumbnailPolicy tests live in KoikatsuSceneGallery.Tests/Gallery/ViewportThumbnailPolicyTests.cs (mirrors Helpers/Gallery). They were moved out of Thumbnails/ThumbnailRevealTrackerTests.cs, where they used to sit as a second class.
Coverage: inclusive range bounds, single-tile range, firstVisible=0 is a known range, scrolling wins over everything (even an unknown range), unknown range (first<0 or last<first) makes every tile Visible.

## Tried and ruled out
Nothing.

## Watch out
Don't add a second ViewportThumbnailPolicyTests class back in ThumbnailRevealTrackerTests.cs. Lane() is a lane-selection policy, not a layout algorithm; the visible range itself comes from ViewportRangeEstimator (its own tests are in Tests/Gallery).
