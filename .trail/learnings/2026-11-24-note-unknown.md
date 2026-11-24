---
title: "設定儲存失敗：換檔被拒的成因與修法"
author: Unknown
date: 2026-11-24
branch: master
cost: { minutes: 38, tokens: 355233 }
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
- 「設定尚未儲存」的成因是 `SettingsService.SaveConfigAsync` 的 `File.Move(tmp, config.json, overwrite: true)` 被拒（`UnauthorizedAccessException`，crash.log 已留下 9/5、9/22 兩筆同堆疊紀錄），不是資料夾權限或唯讀屬性。
- 修法：`SettingsService` 內加一把 gate 讓讀寫互斥、`LoadConfigAsync` 改用 `FileShare.ReadWrite | FileShare.Delete`、換檔失敗時以 40/80/120/160 ms 退避重試 5 次，仍失敗才在原檔覆寫（`FileMode.Create` + `FileShare.Read`）。

## Tried and ruled out
- 權限假設：`config.json` 無唯讀屬性（attrib 只有 A），ACL 為 SYSTEM／Administrators／alexc 完整控制；資料夾相同。
- 沙箱假設：`dotnet test` 的 testhost.x86 崩潰在關沙箱後仍相同，不是本 session 沙箱造成。
- 初版把原檔覆寫開成 `FileShare.None`，會被既有讀者擋下（sharing violation）；必須用 `FileShare.Read`。
- `FileShare.Delete` 救不了換檔：本機實測目標檔被任何模式開啟時 `File.Move(overwrite)` 一律 access denied，即使對方允許 delete sharing。

## Watch out
- 這台機器上「目標檔被任何程式開著 → 換檔被拒」是實測行為，不是 .NET 版本差異的理論推測。其他數十個「tmp + File.Move(overwrite)」儲存點（`AtomicJsonFile`、`UserCardRatingStore`、`UsageRecordService` 等）有相同風險，尚未處理。
- 今日（11-24）的執行沒有在 crash.log 留下新紀錄，所以「使用者今天遇到的」是否與 9 月同因仍未證實；已補上 InfoBar 顯示例外型別／訊息／路徑。
- `dotnet test` 仍然跑不了：testhost.x86 `SetParentProcessExitCallback` → `OpenProcess` Win32Exception 5，需 CI。
