---
title: "App opens no window: exception in MainWindow ctor, crash.log unwritable at Low IL"
author: Unknown
date: 2026-12-01
branch: feature/launcher-home
cost: { minutes: 1, tokens: 6274 }
touches:
  - App.xaml.cs
  - Controls/HomeFeatured.cs
  - KoikatsuSceneGallery.Core/Helpers/Settings/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/Infrastructure/AppFiles.cs
  - KoikatsuSceneGallery.csproj
  - MainWindow.Palette.cs
  - MainWindow.xaml
  - MainWindow.xaml.cs
  - Pages/SettingsPage.xaml
  - Pages/SettingsPage.xaml.cs
---

## Decided
- When the app process lives but shows no window and crash.log has nothing new: take `dotnet-dump collect -p <pid> --type Heap`, then `dumpheap -type Exception` / `pe` in `dotnet-dump analyze`. The heap still holds the thrown exceptions, including the ones the logger failed to write.
- LauncherPage lends its BackdropLayer to MainWindow (LauncherBackdropSlot). Remove it with PageRoot.Children.Remove explicitly. During the first navigation, inside the MainWindow constructor, `BackdropLayer.Parent is Panel` did not take it out, and Add threw 0x800F1000 ("already the child of another element"). Moving the backdrop is cosmetic, so it is wrapped in try/catch and the art falls back to the page.

## Tried and ruled out
- Looking for a crash in the Windows Application event log or crash.log: nothing there. The exception was caught and the window was simply never activated.

## Watch out
- Any exception out of `new MainWindow()` (including from NavFrame_Navigated during the constructor's Frame.Navigate) skips `_mainWindow.Activate()`: the process keeps running windowless.
- The repo root's Low Mandatory Level label came back by 2026-12-01 (it was removed on 2026-11-25). At Low IL every write to %LocalAppData%\KoikatsuSceneGallery is denied, logs included, so failures are silent. Check `icacls <repo>` first.
