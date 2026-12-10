---
title: "Studio companion review fixes: Unity/uGUI pitfalls and host load ordering"
author: Unknown
date: 2026-12-03
branch: fix/titlebar-dpi-frame
cost: { minutes: 23, tokens: 304746 }
touches:
  - KoikatsuSceneGallery.Core/Services/StudioCompanion/CardFactsCache.cs
  - KoikatsuSceneGallery.Core/Services/StudioCompanion/StudioIndexBuilder.cs
  - KoikatsuSceneGallery.Tests/StudioCompanion/StudioIndexBuilderTests.cs
  - KoikatsuSceneGallery.Tests/StudioCompanion/CardFactsCacheTests.cs
  - Services/StudioCompanion/StudioCompanionService.cs
  - docs/handoffs/phase-191.md
---

## Decided
- Platform hooks are installed in PluginEntry.Awake via #if KKS PlatformBootstrapKKS.Install() / else PlatformBootstrapKK.Install(); shared project cannot reference the per-game class otherwise.
- The plugin never calls Studio.SaveScene; loading a scene always goes through the in-window confirm dialog (StudioWindow.ShowConfirm).
- onDone (writes the "used" event) runs after LoadSceneCoroutine via PlatformUtil.Then.
- Thumbnails: PlatformUtil.TryFileUri (Uri.AbsoluteUri) + PlatformUtil.FitWithin (max 512); cache cleared on close/tab switch, ThumbSink.Cache detached while closed.
- Overlay: Prune before Apply, strictly-later generatedAt.
- Host: until all three galleries have loaded this session, inbox events for unknown cards return Retry and CardFactsCache.Refresh runs with forgetUnlisted:false (character/coordinate galleries may never load in a session).

## Tried and ruled out
- Waiting for all three galleries before the first export: character/coordinate warm-up only runs when author info is available, so the export could never happen.

## Watch out
- VirtualGrid content pivot is (0.5,1): anchoredPosition.y is the scrolled distance (positive), not negative.
- KK WWW.texture allocates a new Texture2D on every access; read it once.
- Removing from a Dictionary while enumerating its Values (ThumbnailCache.Dispose) throws.
- None of this is verified in-game yet.
