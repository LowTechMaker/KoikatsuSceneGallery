---
title: Launcher scene wall depth styles and the settings live preview
author: Unknown
date: 2026-12-03
branch: feat/launcher-ux-overhaul
cost: { minutes: 29, tokens: 195110 }
touches:
  - Controls/LauncherInstallsDialog.cs
  - KoikatsuSceneGallery.Core/Helpers/Settings/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/Launcher/GameInstallation.cs
  - KoikatsuSceneGallery.Core/Services/Launcher/LauncherCustomization.cs
  - KoikatsuSceneGallery.Core/Services/Launcher/LauncherStateStore.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherCoreTests.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherPerformanceTests.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherServiceAndViewModelTests.cs
  - Pages/LauncherPage.Wall.cs
  - Pages/LauncherPage.xaml
---

## Decided
- The wall's look is GameInstallation.WallTuning (Depth, Motion, Dim, each 0 to 1); the default (0, 0, 0.45) is the old flat still wall, so older launcher.json files look unchanged. LauncherStateStore.Upgrade turns a null or out-of-range WallTuning into a clamped one.
- All the depth and motion maths is in Core: SceneWallMotion (three presets: Classic, DepthPulse, Immersive; Layer(row, column) = (2*row + column) mod 3; Pose per layer; a 0.6 s entrance; CoverageScale). The launcher page and the settings preview both draw from it, and it is unit tested.
- LauncherPage.Wall: three layer canvases inside the tilted SceneWall, each with one CompositeTransform, so a frame moves three transforms and never touches individual tiles. One CompositionTarget.Rendering hook (WallFrame) mounts waiting tiles within the 2 ms FrameWorkBudget, plays the entrance spotlight (a RadialGradientBrush whose radius grows) and moves the layers. It is hooked only while there is work (waiting tiles, an entrance, or Motion > 0 with animations on).
- Settings: a LauncherMiniStage (code-only UserControl) under the install tabs, and a "wall style" SettingsExpander that shows only in wall mode. Its content is a Segmented control with the three presets; its items are depth/motion/dim sliders, saved after a 300 ms debounce. The preview's wall uses only thumbnails that are already cached.
- The scene wall's SettingsExpander is not the background SettingsExpander that was ruled out earlier: it always has three slider items, so it is never empty.

## Tried and ruled out
- A layer formula of row*5 + column*3: column*3 is a multiple of 3, so whole rows landed on one layer. A unit test catches this now.

## Watch out
- A slider save pending when the user switches install tabs belongs to the tab being left: LauncherProfileBar_SelectionChanged flushes it first.
- Theme brushes looked up in code (Application.Current.Resources) follow the app's theme, not a control's RequestedTheme. The dark preview therefore hard-codes #202020 for SolidBackgroundFillColorBase.
- Layers drawn smaller need tiles from farther out: VisibleTiles is computed per layer with the window scaled by 1/scale, plus the drift margin.
- trail check flags many lexical false positives for this area (sidecar, split button, page file); read what each one says before acting on it.
