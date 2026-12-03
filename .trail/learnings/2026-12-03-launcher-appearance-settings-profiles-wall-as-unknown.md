---
title: "Launcher appearance settings: profiles, wall as a background mode, screenshot folder"
author: Unknown
date: 2026-12-03
branch: refactor/code-health
cost: { minutes: 12, tokens: 328705 }
touches:
  - Controls/LauncherInstallsDialog.cs
  - KoikatsuSceneGallery.Core/Helpers/Settings/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/Launcher/GameInstallation.cs
  - KoikatsuSceneGallery.Core/Services/Launcher/LauncherCustomization.cs
  - KoikatsuSceneGallery.Core/Services/Launcher/LauncherStateStore.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherCoreTests.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherPerformanceTests.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherServiceAndViewModelTests.cs
  - Pages/LauncherPage.xaml
  - Pages/LauncherPage.xaml.cs
---

## Decided
- User decision 2026-12-03: the scene wall is one of the background choices (LauncherBackgroundMode.SceneWall), not a switch over the background. GameInstallation.SceneWall bool and RandomScene stay only for old launcher.json; LauncherStateStore.Upgrade turns both into SceneWall on load.
- Wall mode never shows LauncherBG.png first: LauncherViewModel.UsePlainBackground drives LauncherPage's PlainBackdrop (SolidBackgroundFillColorBaseBrush) vs GradientBackdrop; ChooseBackground is called before any disk read when the wall is on.
- Settings > Launcher > appearance: installs are SelectorBar tabs (LauncherProfileBar) over one grouped Border of cards; the background picture card shows only in picture mode, the screenshot folder card only in random screenshot mode.
- Random screenshots come from GameInstallation.ScreenshotFolder (null = UserData/cap); LauncherCustomization.ResolveScreenshotFolder falls back to cap when the chosen folder is gone. The listScreenshots delegate now receives the screenshot folder, not the game folder.
- Character: one card with file name + SplitButton (menu: back to the game's Chara.png) + a "show character" ToggleSwitch (On = !HideChara).

## Tried and ruled out
- SettingsExpander for the background (Windows "Personalize your background" style): an empty expander in wall mode still shows a chevron; Visibility-toggled cards are simpler.

## Watch out
- SettingsSearchIndexTests checks that the index matches every SettingsCard x:Uid in SettingsPage.xaml, including the cards hidden by mode; keep SettingsSearchIndex in sync.
- The launcher backdrop is lent to MainWindow; ThemeResource there resolves Dark only because RootLayout.RequestedTheme is set to Dark while the launcher is shown.
