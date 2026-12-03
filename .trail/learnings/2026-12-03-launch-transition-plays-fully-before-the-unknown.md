---
title: Launch transition plays fully before the game starts
author: Unknown
date: 2026-12-03
branch: feat/launcher-ux-overhaul
cost: { minutes: 12, tokens: 72079 }
touches:
  - KoikatsuSceneGallery.Core/Services/Launcher/LauncherStage.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherStageTests.cs
  - KoikatsuSceneGallery.Tests/Launcher/SceneWallMotionTests.cs
  - MainWindow.Launcher.cs
  - Pages/LauncherPage.Launch.cs
  - Pages/LauncherPage.Wall.cs
  - Pages/LauncherPage.xaml
  - Pages/LauncherPage.xaml.cs
  - Strings/en-US/Resources.resw
  - Strings/zh-Hans/Resources.resw
---

## Decided
- User report 2026-12-03 (screen recording): a game started at the click, together with its BepInEx console, took the focus, froze the second half of the transition, and the 0.95 s minimise cut off the end. Now the transition plays to its last frame first, and only then is the process started. LauncherStageMachine.TryTakeStart answers true once per launch, in GameRunningHidden with the start still pending.
- With the process starting after the transition, MainWindow's plain GameStarted -> minimise is already at the right moment. The page's minimise-ownership flag and the restore-after-failed-launch path were removed.
- The curve (LaunchTransitionCurve) is 1.55 s:
  - The front UI fades out within 0.4 s.
  - The layers reach their end scales by 0.65 s (LayerEndScales 1.15 / 1.4 / 2.0, back to front); the nearest layer fades out (LayerOpacity).
  - Darkness rises to 0.55 during the fly-through and to 1 over 1.25-1.55 s.
  - The title shows from 0.45 to 1.25 s and fades in the close.
- In GameRunningHidden only the dark field (LaunchDark), the "name · running" note and the button row show. InstallSwitcher, NewsPanel and CharaHost are set to opacity 0 and stop taking hits (no layout shift). The featured cards are suspended, and parallax is ignored outside Idle.

## Watch out
- The game is not started if the user leaves the page during the transition: StopLaunchTransition finishes the transition, which completes _transitionDone, so LaunchGameAsync continues and starts it.
- OnNavigatedTo resumes the featured cards before the stage sync; it suspends them again when the stage is still GameRunningHidden.
