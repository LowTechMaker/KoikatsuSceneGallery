---
title: Four features implemented P1-P3; missing-mod needs UAR not KKEx GUIDs
author: Unknown
date: 2026-11-24
branch: master
cost: { minutes: 22, tokens: 154562 }
touches:
  - Controls/AuthorInspector.cs
  - Controls/HomeStats.cs
  - Controls/UiMetrics.cs
  - KoikatsuSceneGallery.Core/Helpers/HomeThemes.cs
  - KoikatsuSceneGallery.Core/Helpers/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Tests/HomeThemesTests.cs
  - MainWindow.Palette.cs
  - MainWindow.xaml.cs
  - Pages/AuthorsPage.xaml
  - Pages/AuthorsPage.xaml.cs
---

## Decided
Four requested features (2026-11-24), planned in phases and P1-P3 implemented: P1 authors page details pane (AuthorInspector) removed entirely, single click now opens the author page (user's choice); P2 "simple mode" setting (ConfigData.SimpleModeEnabled) hides discovery/rating/usage/tags/localsources/import nav entries + ExploreNavHeader, guards NavigateToSection and the palette, hides home stats' unrated/import rows, and limits theme shelves to NeverPlayed+DustyFavourites via a new HomeThemes.Pick allowed parameter; P3 import page's paste-and-search only acts when nothing is selected (gate in TryFillArtworkFromClipboard on HasSelectedReviewItems) and the URL row moved out of SelectionBar into a new always-visible LookupBar, Get metadata disabled without a selection. Handoffs: docs/handoffs/phase-127.md, phase-128.md.
P4 (missing-mod flagging) blocked on sample files from the user: chara/outfit/scene cards with zipmods. Scope agreed: missing zipmods only, matched via UAR data (com.bepis.sideloader.universalautoresolver ResolveInfo) against a persisted installed-mod index; scene cards need a new parser (SceneModReader, not SceneMetadataParser).
## Tried and ruled out
- Matching KKEx plugin GUIDs against the zipmod manifest index: two different namespaces (KKABMX.Core vs zipmod GUID) — would report every card as missing. Must read UAR ResolveInfo instead.
- Putting scene mod parsing into SceneMetadataParser: it feeds the scene_metadata cache; would force MessagePack parsing on every scan and a cache version bump. Read on demand in the detail pane instead, like MetadataPanel does.
## Watch out
- KKEx map keys are plugin GUIDs; the zipmod dependency list lives inside the com.bepis.sideloader.universalautoresolver entry — its exact layout must be confirmed with a sample, not from memory.
- title-bar platform switch was permanently hidden 2026-11-18 (_originSelectorAvailable=false) — the "title bar platform switch" to hide in simple mode did not exist; the earlier learning saying otherwise is outdated.
- HomeViewModel theme shelves DO apply the rating filter (ChooseThemes builds from Live()); the older "shelves ignore the rating filter" claim is outdated.
- Local testhost.x86 aborts at startup on this machine (even --list-tests), so dotnet test cannot run locally; CI runs the suite. Build only.
- Simple-mode nav hiding must stay inside SetNavItemVisibility: ApplyNavVisibility reruns on tag-cloud/origin changes and would re-show tags otherwise.
