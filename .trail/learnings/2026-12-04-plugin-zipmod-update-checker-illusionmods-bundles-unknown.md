---
title: "Plugin/zipmod update checker: IllusionMods bundles, range reads, agent split"
author: Unknown
date: 2026-12-04
branch: fix/titlebar-dpi-frame
cost: { minutes: 16, tokens: 321189 }
touches:
  - App.xaml.cs
  - Helpers/Shell/Glyphs.cs
  - KoikatsuSceneGallery.Core/Helpers/Infrastructure/AppTiming.cs
  - KoikatsuSceneGallery.Core/Helpers/Settings/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/Infrastructure/AppFiles.cs
  - MainWindow.Palette.cs
  - MainWindow.xaml
  - MainWindow.xaml.cs
  - Pages/SettingsPage.xaml
  - Pages/SettingsPage.xaml.cs
---

## Decided
- IllusionMods release assets are bundles (KK_Plugins_<date>.zip, KK_BepisPlugins_r*.zip, IllusionFixes_Koikatsu_v*.zip, KKS_ModdingAPI_v*.zip; BetterPenetration also ships zipmods). Tag version != DLL version, so updates are matched by [BepInPlugin] GUID/version read from each DLL entry and manifest.xml from nested zipmods.
- Asset game selection by name token: KK_/KKS_ prefix or _Koikatsu_/_KoikatsuSunshine_; other game tokens skipped; no token = generic.
- Read remote zips via HTTP Range (central directory + only entries whose name matches an installed file); GitHub assets and Apache mirrors send Accept-Ranges: bytes. Whole download is only a fallback.
- Other sources: GitHub owner/repo and Apache/nginx autoindex (betterrepack layout: author folders, "[Author] Name v1.0.zipmod").
- Core engine lives in KoikatsuSceneGallery.Core/Services/ModUpdates (contracts in ModUpdateContracts.cs, facade ModUpdateEngine). Host ModUpdateService does lifetime, daily check, activity, install refusal while the game runs. UI is a footer nav page "modupdates" with a badge; sources are managed on that page, not on SettingsPage.
- Settings are persisted through SettingsViewModel (ConfigData is rebuilt from VM properties on save, so every new config field must be a VM property). GitHub token is DPAPI-protected with PluginCore DpapiSecretProtector.

## Tried and ruled out
- Matching by release tag or asset-name version: wrong for multi-DLL bundles.
- Unauthenticated GitHub API without ETags: 60 req/h is too few for an org scan; use conditional requests and only re-query repos whose pushed_at changed.

## Watch out
- Lead agent must not answer another agent's permission prompts (opencode asking to read the scratchpad); the user has to approve.
- ModUpdatesViewModel builds failure keys dynamically (ModUpdates_Failure_<Kind>, ModUpdates_Refused_<Refusal>); keep resw in sync if enums change.
- Glyphs.cs and Styles/Tokens.xaml both need a new glyph (GlyphModUpdates = E777).
