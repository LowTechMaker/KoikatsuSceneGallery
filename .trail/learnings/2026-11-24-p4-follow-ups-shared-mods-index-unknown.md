---
title: "P4 follow-ups: shared mods index, migrationInfo, CSV missing column, testhost cause"
author: Unknown
date: 2026-11-24
branch: master
cost: { minutes: 24, tokens: 764109 }
touches:
  - App.xaml.cs
  - Controls/AuthorInspector.cs
  - Controls/CardInspector.cs
  - Controls/HomeStats.cs
  - Controls/MetadataPanel.cs
  - Controls/UiMetrics.cs
  - KoikatsuSceneGallery.Core/Helpers/HomeThemes.cs
  - KoikatsuSceneGallery.Core/Helpers/SettingsSearchIndex.cs
  - KoikatsuSceneGallery.Core/Services/AppFiles.cs
  - KoikatsuSceneGallery.Core/Services/CardMetadataExport.cs
---

## Decided
- The installed-mods index (installed_mods.v1.json, InstalledModService) is the one source of what is in the mods folders. ModInstallService.PlanAsync uses InstalledModService.ReadForInstallAsync + InstalledModSnapshot.ToIndex(); ZipmodManifestCache only reads the files being imported.
- Index schema 2 keeps the whole ZipmodManifest per file (version, games, migrations). A schema-1 file is ignored and rescanned.
- zipmod `<migrationInfo><info MigrationType GUIDOld GUIDNew/>` counts as taking over the old GUID when the new one is installed (or StripGUID). Per-item Migrate also counts: an unfounded "missing" is worse than a missed one.
- CSV MissingZipmods is joined with ";" like KKManager; null (unknown) leaves the column empty.
- ReadForInstallAsync ignores the Settings switch: installing needs the folder state.

## Tried and ruled out
- testhost crash (SetParentProcessExitCallback, Win32Exception 5) was not a test-SDK bug: it was the Low integrity label on the repo root (same as the settings-save failure). Removing the label fixed it.
- An earlier learning said HomeThemes shelves still need a rating filter: ChooseThemes already goes through Live(). Another said the title-bar platform switch needs handling: it is permanently hidden (MainWindow.xaml.cs).

## Watch out
- MessagePackWriter is a ref struct. Test helpers must pass it by ref (delegate void WriteBody(ref MessagePackWriter w)); passing by value writes into an unflushed copy and yields empty bytes.
- InstalledModService.Changed fires on a background thread; with no game folder it fires only when the state changes, otherwise the panel's Show → EnsureScanned → Changed loops.
- ModInstallService's constructor is internal because it takes the internal InstalledModService.
- The migrationInfo format was written from memory of Sideloader's source, not checked against a real zipmod.
