---
title: "Launcher home: installs list separate from mod folders"
author: Unknown
date: 2026-12-01
branch: feature/launcher-home
cost: { minutes: 29, tokens: 274740 }
touches:
  - App.xaml.cs
  - Controls/HomeFeatured.cs
  - KoikatsuSceneGallery.Core/Helpers/Settings/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/Infrastructure/AppFiles.cs
  - MainWindow.Palette.cs
  - MainWindow.xaml
  - MainWindow.xaml.cs
  - Pages/SettingsPage.xaml
  - Pages/SettingsPage.xaml.cs
  - Strings/en-US/Resources.resw
---

## Decided
- User decision 2026-12-01: the launcher keeps its own list of game installs (one per plugin branch; e.g. two KK folders + KKS) in launcher.json (AppFiles.LauncherState, LauncherStateStore), apart from config.json. This supersedes the earlier note "don't add a second game-path setting".
- Mod install and missing-mod check stay on KoikatsuGameFolder / KoikatsuSunshineGameFolder, untouched ("照原樣來，不要修改"). First run seeds installs from those two folders, read-only.
- LauncherPage is the start page (tag "home"); the old HomePage is unchanged and reached via RecommendedNavItem (tag "recommended"). HomeFeatured has a compact mode for the launcher's news panel.
- Exe names, setup.xml elements, registry value names and BepInEx toggles follow IllusionLaunchers' KK/KKS source.

## Tried and ruled out
- Storing installs in ConfigData: SettingsViewModel.SaveConfigAsync rebuilds ConfigData from VM fields, so new fields get lost, and the launcher must not be able to touch the mod folders.
- AccentSplitButtonStyle as a StaticResource: not confirmed to exist in WinUI 3 and a missing StaticResource only fails at runtime; the start button sets accent brushes directly.

## Watch out
- Editing CRLF files with Python text mode writes LF and rewrites the whole file (happened to the three Resources.resw); write bytes with CRLF.
- A game started from a repo build inherits Low IL and may fail to write UserData; LauncherService.RunsAtLowIntegrity drives a warning bar.
- Recommended data only loads in HomePage.OnNavigatedTo; LauncherPage repeats the minimal load (ActivateThumbnailRequests, LoadCards, EnsureLoadedAsync, Refresh).
