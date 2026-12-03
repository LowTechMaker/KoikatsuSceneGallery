---
title: XAML Opacity has no effect after a composition opacity animation
author: Unknown
date: 2026-12-03
branch: feat/launcher-ux-overhaul
cost: { minutes: 27, tokens: 106468 }
touches:
  - App.xaml.cs
  - KoikatsuSceneGallery.Core/Services/Infrastructure/ShutdownCoordinator.cs
  - KoikatsuSceneGallery.Tests/Infrastructure/ShutdownCoordinatorTests.cs
  - Pages/LauncherPage.Launch.cs
  - Pages/LauncherPage.xaml
  - Pages/LauncherPage.xaml.cs
  - KoikatsuSceneGallery.Core/Services/Launcher/LauncherStage.cs
  - KoikatsuSceneGallery.Tests/Launcher/LauncherStageTests.cs
  - Strings/en-US/Resources.resw
  - Strings/zh-Hans/Resources.resw
---

## Decided
- To hide or fade an element that has had a CardMotion.Entrance (or any other composition opacity animation), set the visual's own opacity: call ElementCompositionPreview.GetElementVisual(element), then StopAnimation("Opacity"), then set Opacity. LauncherPage.SetFrontOpacity does this for NewsPanel, NoticeStack, LowIntegrityBar, CharaHost and StartArea.
- The launcher's launch/running field uses SolidBackgroundFillColorBaseBrush (user request: WinUI grey, not black).
- ShutdownParticipant has a Name. When the 5 s ShutdownWait runs out, App.MetadataShutdownTimeout logs "Still stopping after 5 s: <names>".

## Tried and ruled out
- Setting XAML UIElement.Opacity on the entrance-animated launcher panels: once an animation has run on the visual's opacity, the visual keeps the animated value. The recommended panel stayed visible both during the launch transition and while the game ran.

## Watch out
- Coming back to the launcher page replays PlayEntrance, which fades the panels in again. Reapply the hidden state after it (OnNavigatedTo does this when the stage is GameRunningHidden).
- The slow-close timeout (App.MetadataShutdownTimeout) was already happening on 2026-12-03 02:38, before the launcher work. Its cause is still unknown: read the names in crash.log after the next close.
