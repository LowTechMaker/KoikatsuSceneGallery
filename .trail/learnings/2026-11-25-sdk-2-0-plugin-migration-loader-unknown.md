---
title: "SDK 2.0 plugin migration: loader delegation and probe gotchas"
author: Unknown
date: 2026-11-25
branch: master
cost: { minutes: 1, tokens: 12257 }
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

## Decided
- 2026-11-25 M2-2 (BepisDb → SDK 2.0/Core 1.0) 遷移完成並通過 gate：108/108、Verify-Plugin.ps1 PASS、PluginLoadProbe PASS。沒有 commit。
- Bepis 的 Cloudflare 挑戰改成 fetch 遇到 403/挑戰頁時由 runtime 開一次 Core WebViewPage 檢查視窗；成功才換 session generation、重試一次，未完成冷卻 60 秒（BepisDbRuntime.ChallengeCooldown）。
- 插件 cookie 從 settings.json 移到 session.json（DPAPI），舊檔只讀不寫，回滾 1.x 仍可用。

## Tried and ruled out
- 以為 PluginLoadProbe 能驗證任何插件：它原本只驗過 updater（IUpdateSource），一碰到 provider 能力就 NRE。
- 以為 1.x 的 WebView2 共用清單夠用：`Microsoft.Web.WebView2.Core.Projection`（CsWinRT 投影的 assembly 名）不在清單，插件自帶副本會在插件 ALC 形成第二個 CoreWebView2 型別身分。

## Watch out
- 介面的繼承成員用 Type.GetProperty 取不到，要 GetInterface(宣告介面).GetProperty；probe 比較 ProviderId 要比「值」而不是 (能力, 值) tuple，否則同一 plug in 的 IArtworkSource/IAuthorSource 會被判成兩個平台。
- 需要 Core 的插件要在 probe 加 `--app <宿主輸出目錄>`：Core 必須從 Plugins\SceneGallery.PluginCore\ 載入 default context，WebView2/WinRT 也要從 app 目錄解析。
- Default.LoadFromAssemblyPath 對已載入的同 identity 會拋錯；PluginLoadContext.LoadShared 先查 Default.Assemblies，其次 app 目錄，最後才用插件副本。
- 插件的測試 csproj 也要設 WebView2EnableCsWinRTProjection*，否則 MSB3277（WindowsBase 4 vs 5）。
- 測試用 Assert.Throws 包回傳 Task/ValueTask 的呼叫會被 xUnit2014+CS0619 擋下，要用同步 void lambda（`_ = call();`）或 Assert.ThrowsAsync。
- \`docs/\` 在主程式 repo 被 .gitignore 忽略，交接文件不會出現在 git status。
