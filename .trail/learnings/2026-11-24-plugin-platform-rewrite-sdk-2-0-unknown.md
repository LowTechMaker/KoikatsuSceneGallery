---
title: "Plugin platform rewrite: SDK 2.0, installable Core, shared WebView2 profile"
author: Unknown
date: 2026-11-24
branch: master
cost: { minutes: 14, tokens: 298463 }
touches:
  - docs/plugin-architecture.md
  - docs/plugin-conventions.md
  - ".tmp-fast/CHANGELOG.md"
  - ".tmp-fast/README.md"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000000.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000004.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000008.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000012.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000016.png"
  - ".tmp-fast/corpus/gallery/root00/folder000/card000020.png"
---

## Decided
- 2026-11-25 the user chose to rewrite the plugin platform: SDK 2.0 (breaking, no 1.x adapter), an installable shared Core DLL replacing the source-only PluginCommon (supersedes ADR-001), and a host-owned WebView2 profile shared by Pixiv and Fanbox by default (per-plugin "separate login" option; Patreon and Bepis keep their own). Recorded as ADR-005 (proposed) in docs/plugin-architecture.md; plan in the session plan file, milestones M0-M4, baseline in validation/plugin-platform-20261125/baseline.
- Current facts to start from: SDK is 1.7.0 (docs said 1.3.0); six plugin repos, not four; PluginService.cs does 11 `is` checks in InstantiateAndInitialize; Fanbox and Patreon WebViewHost differ by 3 lines after renaming.

## Tried and ruled out
- Extracting only WebView host and PluginSettings into source-only PluginCommon (the first plan): dropped because the user wants a dependency installed before plugins, not code compiled into each DLL.
- Keeping an SDK 1.x adapter in the host: ruled out by the user, it contradicts dropping historical patches.

## Watch out
- Pixiv plugin is fully anonymous (no cookie code at all); only Bepis uses ICookieSetupProvider, and CookieSetupDialogService hardcodes cf_clearance. "Share cookies" therefore means sharing a WebView2 profile, not an existing cookie store.
- GitHubReleaseUpdatePlugin is owned by another Windows user, so git refuses it; pass `-c safe.directory=<path>` per call and never edit global git config. Patreon has no commits; MegaLinks is not a git repo.
- BepisDbPlugin/.claude/worktrees/ holds old duplicate sources; keep it out of builds and hashes.
