---
title: Avalonia project removed
author: Unknown
date: 2026-12-02
branch: feature/launcher-home
cost: { minutes: 2, tokens: 62297 }
touches:
  - App.xaml.cs
  - Controls/HomeFeatured.cs
  - KoikatsuSceneGallery.Core/Helpers/Settings/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/Infrastructure/AppFiles.cs
  - KoikatsuSceneGallery.Tests/General/BugfixPropertyTests.cs
  - KoikatsuSceneGallery.Tests/Shell/ResourceParityTests.cs
  - KoikatsuSceneGallery.csproj
  - MainWindow.Palette.cs
  - MainWindow.xaml
  - MainWindow.xaml.cs
---

## Decided
- KoikatsuSceneGallery.Avalonia is dead (user: "完全沒用了"). Directory deleted; it held only gitignored build output (artifacts/bin/obj), no tracked source, not in the .sln.
- Removed its entries from KoikatsuSceneGallery.csproj DefaultItemExcludes and the directory-exclude lists in BugfixPropertyTests.EnumerateAppFiles and ResourceParityTests.ExcludedDirectories.

## Tried and ruled out
- Editing Avalonia mentions in docs/rewrite, docs/ui-overhaul, docs/handoffs/phase-109.md: left as history (docs/* is gitignored).

## Watch out
- Don't reintroduce an Avalonia project or exclude entries; WinUI is the only UI.
