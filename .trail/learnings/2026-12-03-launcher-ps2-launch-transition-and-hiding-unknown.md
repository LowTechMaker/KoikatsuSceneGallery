---
title: Launcher PS2 launch transition and hiding the wall while the game runs
author: Unknown
date: 2026-12-03
branch: feat/launcher-ux-overhaul
cost: { minutes: 18, tokens: 110217 }
touches:
  - MainWindow.Launcher.cs
  - Pages/LauncherPage.Wall.cs
  - Pages/LauncherPage.xaml
  - Pages/LauncherPage.xaml.cs
  - Strings/en-US/Resources.resw
  - Strings/zh-Hans/Resources.resw
  - Strings/zh-Hant/Resources.resw
  - KoikatsuSceneGallery.Core/Services/Launcher/LauncherStage.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherStageTests.cs
  - Pages/LauncherPage.Launch.cs
---

## Decided
- The page's life around a launch is LauncherStageMachine (Core): Idle -> LaunchingTransition -> GameRunningHidden -> Idle. It keeps LaunchPending from the click until LaunchAsync returns, so seeing "no game running" during that window does not count as the game having ended.
- The transition is LaunchTransitionCurve (Core, 1.15 s). Fly-through 0-0.6 s: the layers scale out by LayerScale, nearest fastest, and the chrome fades. Title 0.35-0.95 s. Hand-over at 0.95 s, then everything fades by 1.15 s. The page applies it on its own CompositionTarget.Rendering hook (LauncherPage.Launch.cs); the wall's frame hook stays off unless the stage is Idle.
- Game end: there is no new WaitForExitAsync. LauncherService already follows Process.Exited, with a HasExited check for a process gone before the subscription, and raises Changed. The page reads that in RunRefresh and on OnNavigatedTo through SyncStageWithGame, on the UI thread with _onPage checked.
- Minimise: MainWindow keeps doing it. While the transition plays, MainWindow.LaunchTransitionOwnsMinimize makes its GameStarted handler skip, and the page calls MinimizeForRunningGame at the hand-over. With animations off nothing is claimed and the old minimise-on-start runs. A failed start after the hand-over calls RestoreAfterFailedLaunch.
- The existing health-check gate (ConfirmLaunchAsync) still runs before the transition, so a start the user cancels plays nothing.

## Tried and ruled out
- Catching only Win32Exception/InvalidOperationException/IOException around LaunchAsync: any other exception left the start button locked. It is a bare catch that aborts and rethrows now.

## Watch out
- ApplySceneWall, ApplySceneWallTuning and LayoutSceneWall return early when the stage is not Idle; RestoreFromGame puts the wall back up, with its entrance.
- Leaving the page mid-transition finishes it at once (StopLaunchTransition), hand-over included.
