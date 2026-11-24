---
title: "Missing-mod check: UAR ModIDs from card bytes vs installed zipmod index"
author: Unknown
date: 2026-11-24
branch: master
cost: { minutes: 23, tokens: 505129 }
touches:
  - App.xaml.cs
  - Controls/AuthorInspector.cs
  - Controls/CardInspector.cs
  - Controls/HomeStats.cs
  - Controls/UiMetrics.cs
  - KoikatsuSceneGallery.Core/Helpers/HomeThemes.cs
  - KoikatsuSceneGallery.Core/Helpers/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/AppFiles.cs
  - KoikatsuSceneGallery.Tests/HomeThemesTests.cs
  - MainWindow.Palette.cs
---

## Decided
- A card's required zipmods = UAR (`com.bepis.sideloader.universalautoresolver`) ResolveInfo ModIDs, not the KKEx plugin GUIDs (different namespace). Same key on scene, character and outfit cards; value is `[version, map]`.
- Character/outfit map: `info` = list of binary-wrapped msgpack maps (`ModID`). Scene map: `itemInfo` (same), `patternInfo` (`ObjectPatternInfo[*].GUID`), `mapInfoGUID`/`rampInfoGUID`/`filterInfoGUID` strings. Verified on 64 user-supplied sample PNGs.
- Scene's own UAR block comes after the `【KStudio】` token; embedded characters' blocks come before it. Found by byte scan for the key (`D9 2A` + name), no scene-format parsing; CardModRequirementsReader in Core.
- Installed index is persisted (installed_mods.v1.json, path/size/mtime -> guid) and only trusted after a verification scan in the current run; before that the UI says "checking", never "missing".
- Any configured game's mods folder having the GUID counts as installed (outfit cards have no known game).

## Tried and ruled out
- The plan's `StudioResolveInfo` key does not exist in the samples.
- PowerShell cannot do Span/ReadOnlySpan scans; use Python or a scratch C# project referencing Core for byte-level probing.

## Watch out
- `dotnet test` testhost.x86 crashes at startup on this machine (Win32Exception in SetParentProcessExitCallback); new tests were only build-verified, plus a scratch console run over the samples.
- UAR migration (renamed GUIDs) is not handled; a mod installed only under its new GUID shows as missing.
