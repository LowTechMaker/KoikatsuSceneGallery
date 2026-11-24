---
title: "Four feature requests: mod-missing flags, auto paste-search import, simple mode, author sidebar removal"
author: Unknown
date: 2026-11-24
branch: master
cost: { minutes: 10, tokens: 170665 }
touches:
  - ".tmp-fast/CHANGELOG.md"
  - ".tmp-fast/README.md"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000000.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000004.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000008.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000012.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000016.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000020.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000024.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000028.png"
---

## Decided
User requested four features (2026-11-24, plan-only so far): (1) mod-missing flagging — scan local mods into a database, compare against mods declared by cards, show gaps in card details; (2) import page auto paste-and-search of a link, only active when nothing in the import list is selected; (3) "simple mode" — a way to use the app without auto-classification, just browse scenes; (4) remove the right-hand sidebar (AuthorInspector) from the authors overview page. No direction chosen yet; planning session.
## Tried and ruled out
Nothing implemented; existing building blocks identified instead: ModInstallService (Services/ModInstallService.cs) + InstalledModIndex (KoikatsuSceneGallery.Core/Services/ModInstallation.cs) already scan local zipmods by GUID and treat installed/pending mods as "already have" (TryGetLibraryLookupAsync) — that is the base for missing-mod comparison. ImportViewModel.StageModsAsync collects PendingMods before any write. Settings gotcha below applies to any new toggle.
## Watch out
SettingsViewModel.SaveConfigAsync rebuilds ConfigData from VM fields: any new ConfigData field must be loaded AND saved by the VM or it is wiped on next save. Authors page pane structure and AuthorInspector live in Pages/AuthorsPage.xaml(.cs) + Controls/AuthorInspector.cs (waves 16-17). docs/play-first/PLAN.md stage 4 already plans nav slimming — simple mode should be designed against it, not on top of the old 9-item nav.
