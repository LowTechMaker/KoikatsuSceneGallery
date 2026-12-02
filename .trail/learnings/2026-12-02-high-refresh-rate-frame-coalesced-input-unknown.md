---
title: "High refresh rate: frame-coalesced input and VSync wall mounting"
author: Unknown
date: 2026-12-02
branch: feature/launcher-home
cost: { minutes: 17, tokens: 90661 }
touches:
  - Controls/CardLoupe.cs
  - Helpers/Shell/RenderingFrameCoalescer.cs
  - KoikatsuSceneGallery.Core/Helpers/Infrastructure/SnapshotThenLiveSlot.cs
  - KoikatsuSceneGallery.Core/Helpers/Visuals/FrameCoalescer.cs
  - KoikatsuSceneGallery.IntegrationTests/SceneCardCachePersistenceTests.cs
  - KoikatsuSceneGallery.Tests/Infrastructure/FrameCoalescerTests.cs
  - KoikatsuSceneGallery.Tests/Infrastructure/SnapshotThenLiveSlotTests.cs
  - Pages/LauncherPage.Wall.cs
  - Services/Card/CardCacheService.cs
  - Services/Rating/SceneRatingResolver.cs
---

## Decided
- Input faster than the display goes through RenderingFrameCoalescer<T> (UI) over FrameCoalescer<T> (Core state machine): PointerMoved only Posts the newest value; CompositionTarget.Rendering applies it at most once per frame and unhooks after one idle frame. Used by CardLoupe drag-pan (flush on release; stop on release, capture loss, Close, Unloaded).
- Launcher scene wall mounts tiles from a Rendering pump (only while tiles wait) with FrameWorkBudget(8 items, 2 ms); StopSceneWall unhooks.
- Launcher parallax (DepthFrame) was already per-frame and frame-rate independent; LibraryBrowser has no PointerMoved. Other DispatcherQueueTimers are debounces/cycles, not frame loops: leave them.
- SceneRatingResolver posts state lives in SnapshotThenLiveSlot (snapshot only fills empty; live publishes only while current, under one lock).
- CardCacheService keeps thumbnail paths that arrive before the card's entry (_pendingThumbnails).

## Tried and ruled out
- A readonly RenderingFrameCoalescer field in CardLoupe assigned in the setup code: that code is not the constructor (CS0191, plus a cascading XAML WMC9999). It is created lazily on the first pan.

## Watch out
- CompositionTarget.Rendering is a static event: every subscriber must unhook on page leave / Unloaded / close, or it keeps its owner alive and runs every frame.
