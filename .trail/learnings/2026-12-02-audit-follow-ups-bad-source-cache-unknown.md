---
title: "Audit follow-ups: bad-source cache, sidecar cache stamps, browser activation, snapshot ordering"
author: Unknown
date: 2026-12-02
branch: feature/launcher-home
cost: { minutes: 14, tokens: 109963 }
touches:
  - App.xaml.cs
  - Controls/LibraryBrowser.xaml.cs
  - KoikatsuSceneGallery.Core/Helpers/Gallery/BrowserActivationState.cs
  - KoikatsuSceneGallery.Core/Services/Post/PostMetadataStore.cs
  - KoikatsuSceneGallery.Core/Services/Post/PostSidecarCache.cs
  - KoikatsuSceneGallery.Core/Services/Rating/ScenePostsSnapshotStore.cs
  - KoikatsuSceneGallery.IntegrationTests/GalleryMetadataSessionTests.cs
  - KoikatsuSceneGallery.IntegrationTests/ThumbnailPipelineTests.cs
  - KoikatsuSceneGallery.Tests/Gallery/BrowserActivationStateTests.cs
  - KoikatsuSceneGallery.Tests/Post/PostSidecarCacheOrderingTests.cs
---

## Decided
- ThumbnailCacheService._badSources (key: write ticks + path, session only) skips source cards that opened but failed to decode; IO/locked failures and cache-write failures are NOT recorded (a `decoded` flag separates decode from write).
- PostSidecarCache: every read takes a stamp at start; Store() skips if a later-started read already stored the directory or Invalidate happened after the read started. PostMetadataStore.SidecarsChanged (raised after the write lock) is wired in App to Invalidate.
- LibraryBrowser activation lives in Core BrowserActivationState: Deactivate is idempotent; ResetScope while hidden makes the next Activate scroll to the top.
- Snapshot saves: sequence number taken before the first await; ScenePostsSnapshotStore checks stillCurrent under PathWriteLock.

## Tried and ruled out
- Ordering snapshot saves with only a sequence check before the lock: an older save can pass the check, then write after the newer one. The check must be under the write lock.

## Watch out
- GalleryMetadataSession resumes after `await _preloadCacheAsync` on the captured dispatcher context; a non-cancel exception there used to skip the scan entirely.
- Team rule: agent helper scripts belong in obj/agent-tmp inside the repo, not the user's Temp folder.
