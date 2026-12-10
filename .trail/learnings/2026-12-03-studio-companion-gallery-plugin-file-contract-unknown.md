---
title: "Studio companion: gallery-plugin file contract and multi-agent split"
author: Unknown
date: 2026-12-03
branch: fix/titlebar-dpi-frame
cost: { minutes: 29, tokens: 340967 }
touches:
  - KoikatsuSceneGallery.Core/Services/StudioCompanion/StudioIndexDocument.cs
  - KoikatsuSceneGallery.Core/Services/StudioCompanion/StudioIndexBuilder.cs
  - KoikatsuSceneGallery.Core/Services/StudioCompanion/CardFactsCache.cs
  - KoikatsuSceneGallery.Core/Services/StudioCompanion/StudioInbox.cs
  - KoikatsuSceneGallery.Tests/StudioCompanion/StudioIndexBuilderTests.cs
  - KoikatsuSceneGallery.Tests/StudioCompanion/CardFactsCacheTests.cs
  - KoikatsuSceneGallery.Tests/StudioCompanion/StudioInboxTests.cs
  - Services/Settings/SettingsService.cs
  - ViewModels/SettingsViewModel.cs
  - Pages/SettingsPage.xaml.cs
---

## Decided
- The CharaStudio plugin (KK net35 / KKS net46) talks to KoikatsuSceneGallery only through files: the gallery writes <GameRoot>\UserData\SceneGallery\index.json and the plugin writes inbox\*.json events. The spec is docs/contract.md v1, which Claude owns.
- The plugin must never write card_states.json or user_ratings.json. Those stores read once per session and then overwrite the whole file from memory.
- User ratings exist for scene cards only (CardRatingActions uses only the scene roots). Rating events for character or outfit cards are dropped.
- BetterSceneLoader (KeelPlugins, GPL-3.0) is used as a reference only, with no copied code. The UI is uGUI.
- Load API: Studio.Instance.StartCoroutine(LoadSceneCoroutine(path)). Import API: ImportScene(path).

## Tried and ruled out
- IMGUI was dropped in favour of uGUI so large thumbnail grids stay workable.
- An IPC link to the running gallery was ruled out: the plugin has to work while the gallery is closed.

## Watch out
- The gallery side is in KoikatsuSceneGallery handoff phase-191. Adding a settings card also requires an entry in SettingsSearchIndex, or a test fails.
- The OpenCode (DeepSeek Flash) pane sometimes prints a tool call as text and stops, and it asks permission for Temp probe directories. Check it with wmux read-screen.
