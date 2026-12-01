---
title: "M2-2/M2-3 live load: dual build folders, loader fix must be in the running exe, RID subfolder packaging"
author: Unknown
date: 2026-11-25
branch: master
cost: { minutes: 30, tokens: 631458 }
touches:
  - ".github/workflows/build.yml"
  - ".github/workflows/packages.yml"
  - AGENTS.md
  - App.xaml.cs
  - COMMON-CODE.md
  - Controls/Filmstrip.cs
  - Controls/LibraryBrowser.xaml.cs
  - Controls/ReidentifyDialog.cs
  - Helpers/CardGroupKey.cs
  - KoikatsuSceneGallery.IntegrationTests/ArtworkRefetchScanTests.cs
---

Live test of BepisDB Cloudflare challenge failed with MissingMethodException on IWebViewPage.RunOnWebViewThread<T> although the deployed Core and plugin both had the method.

## Decided
- Root cause was the host build the user actually launched: bin\Debug\...\win-x64\KoikatsuSceneGallery.exe (17:00) predates the PluginLoadContext fix that redirects Microsoft.Web.WebView2.Core.Projection to the default ALC; bin\x64\Debug (18:49) had it. Without the redirect the plugin ALC loads its own Projection copy, CoreWebView2 has two type identities, JIT fails at the memberref.
- Diagnose a running WinUI host with dotnet-dump collect --type Heap then analyze -c modules: duplicate Projection paths show the ALC split immediately.
- Fix packaging: plugin CopyToAppPlugins must exclude $(OutDir)win-*\**; stale 2026-06 RID subfolders were copied into Plugins\<id>\win-x64\.

## Tried and ruled out
- Stale Core NuGet package (repacked byte-identical, hash 8fe4f6c8fe4f769) - not the cause.
- Static signature comparison of IWebViewPage between Core builds - shapes matched, so useless; reproduce the JIT instead.

## Watch out
- Repo has two Debug outputs (bin\Debug from plain dotnet build, bin\x64\Debug from -p:Platform=x64). Always confirm which exe the user launched before believing "the fix is deployed".
- A minimal repro that loads Core+plugin with and without the Projection redirect reproduces the exact live exception without WebView2 or network.
