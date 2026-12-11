開工前先閱讀 [主程式開發準則](docs/app-conventions.md) 與 [外掛工程準則](docs/plugin-conventions.md)。

插件、SDK、Core 套件、插件驗證或範例相關工作，另先閱讀 [插件架構](docs/plugin-architecture.md) 與 [整體交接](docs/plugin-refactor-handoff.md)。不要改回 sibling source reference 或把站點政策移入 Core；Core 只放機制（WebView2 host、drain、期限、原子寫入、DPAPI、限流）。修改契約／依賴規則須同時記錄架構決策和相容性測試，不能只放寬 gate。

## 主程式開發強制準則（摘要，完整規範見 `docs/app-conventions.md`）

1. **禁止裸呼 `ContentDialog.ShowAsync()`**：一律透過 DI 的 `IDialogService.ShowAsync(...)` 開啟並處理 `null` 回傳；全專案僅 `src/KoikatsuSceneGallery/Services/Infrastructure/DialogService.cs` 允許裸呼，且 `DialogGate`/`DialogService` 禁用 `ConfigureAwait(false)`。
2. **背景工作推播化**：耗時或可取消工作一律透過 DI `IBackgroundActivityCenter.Begin(...)` / `Report(...)` 回報（`MainWindow.Activity.cs` 僅為純消費者，禁止硬編碼訂閱服務事件或漏退訂）；`Changed` 事件必須在 lock 外觸發，分塊 I/O 須檢查 `CancellationToken` 並清理半成品。
3. **生命週期與優雅關閉**：持有佇列、計時器、`FileSystemWatcher`、`SemaphoreSlim` 或背景任務的服務須實作 `StopAsync()`/`FlushAsync()` 與 `IDisposable` 並註冊進 `App.xaml.cs` 的 `ShutdownCoordinator`（或於 `MainWindow.Closed` 明確 `Dispose()`）；用 `AsyncOperationDrain` 追蹤進行中操作，終態發布須在資源／`CancellationTokenSource` 釋放（`End(cts)`）之後；啟動期背景任務一律傳入 `App.AppShutdownToken`（`Closed` 只 `SignalShutdown()`，不提前 `Dispose` CTS）。
4. **原子寫入與防抖落盤**：整檔寫入一律使用 `AtomicFileReplace` / `AtomicJsonFile` / `AtomicTextFile`（GUID 暫存檔 + `WriteThrough` + 暫時性失敗退避重試），禁止固定 `*.tmp` 與無重試 `File.Move`；高頻存檔一律經 `AsyncDebouncedSaver` 合併並接軌 `FlushAsync()`，禁用 `.GetAwaiter().GetResult()` 同步阻塞寫檔；非明確要求勿改動 `src/SceneGallery.PluginCore/`。
5. **分層與非同步事件安全**：`KoikatsuSceneGallery.Core` 及純 `net10.0` 基礎設施禁止引用 UI（`Microsoft.UI.*`、`Windows.*`、`UiText`、`App.Services`）；`*.xaml.cs`、`Controls` 與 `ViewModels` 禁做同步磁碟 I/O（由 `ViewModelSyncIoBoundaryTests` 把關）；`async void` 須包 `UiEventGuard.Run`，fire-and-forget 須呼叫 `.Observe(_logger, op)`；事件訂閱於 `Closed`/`OnNavigatedFrom` 成對退訂，`TryEnqueue` 內再檢釋放狀態。
   - **Code-behind / ViewModel 純規則下放原則**：UI 層中的純商業規則、格式化或計算邏輯不專開大搬遷，日後修改到下列熱點檔案時順手下放至 `KoikatsuSceneGallery.Core`：
     - `ImportPage.xaml.cs`、`ImportPage.AuthorCheck.cs`
     - `LauncherPage.Tools.cs`（`FormatDuration`、`FormatWhen`）、`LauncherPage.xaml.cs`（`ScreenPixels`）
     - `RandomDiscoveryPage.xaml.cs`（`Append`、`DealJoker`）
     - `ModUpdatesViewModel`、`SettingsPage.Plugins.cs`、`AuthorsViewModel`、`UsageAnalyticsViewModel`、`HomeViewModel`
   - **僅剩測試呼叫的方法（15 項，日後再檢視去留；明細見本機 `docs/handoffs/test-only-methods-audit.md`）**：
     - `SettingsService.LoadLanguageSync`、`UsageRecordService.DrainAsync`、`BrowserProfileService.LeaseCount` / `ProfileFor`、`CardStateStore.MarkUsedAsync`、`DetailNavigationHelper.FindAdjacentOnRemoval` / `RefreshAfterReload`、`CopySuffix.AreCopiesOfOneName`、`CardOriginNavPolicy.ShowLocalSources`、`CollapseFlightGeometry.OrderByDistance` / `UniformScale`、`AccentRamp.ToHex`、`LocalSourceIdentity.FormatFolderId`、`ImportDestinationPolicy.IsDuplicateFilename`、`ImportReviewWorkspace.ToggleSectionOnly`
6. **三語資源與換行符**：UI 字串異動須同步更新 `src/KoikatsuSceneGallery/Strings/{en-US,zh-Hant,zh-Hans}/Resources.resw`（受 `ResourceParityTests` 把關）；所有專案文字檔一律保持 CRLF（`\r\n`）。
7. **目錄結構規則**：
   - `src/` 放置所有產品程式碼：主產品（GPL-3.0）`src/KoikatsuSceneGallery`（WinUI App）與 `src/KoikatsuSceneGallery.Core`（純 `net10.0` 核心邏輯），以及外掛平台套件（MIT 授權，各自保留獨立 `LICENSE` 與 NuGet 打包流程）`src/SceneGallery.PluginSdk` 與 `src/SceneGallery.PluginCore`。
   - `tests/` 放置所有測試專案：`tests/KoikatsuSceneGallery.Tests`、`tests/KoikatsuSceneGallery.IntegrationTests` 與 `tests/SceneGallery.PluginCore.Tests`。
   - 目錄名稱與 `.csproj` 同名對應；`src/SceneGallery.PluginCore/` 仍須遵守不隨意異動原則，且兩套 NuGet 套件的 `PackageId`、`AssemblyName` 與 `RootNamespace` 維持不變。
8. **測試與提交前驗證門檻**：新增機制或修補競態須補單元／整合測試（禁依賴非決定性列舉順序）；按關注點拆分獨立 commit；完成前必過：
   - `rg -n "\.ShowAsync\(" . -g "*.cs" -g "!**/bin/**" -g "!**/obj/**"`（僅 `DialogService.cs`）
   - `dotnet build KoikatsuSceneGallery.sln -p:Platform=x64 -p:BuildLocalPlugins=false`（0 錯誤）
   - `dotnet test tests/KoikatsuSceneGallery.Tests/KoikatsuSceneGallery.Tests.csproj`
   - `dotnet test tests/KoikatsuSceneGallery.IntegrationTests/KoikatsuSceneGallery.IntegrationTests.csproj`（不加 `-p:Platform=x64`）
   - 大改後執行 `trail build`

<!-- trail:start -->
## Trail — repo context graph

This repo is indexed in `.trail/cache/`: small linked markdown nodes that explain each
system and carry exact file:line spans, kept in sync with the code through git.

For ANY task here — understanding how something works, finding where code lives,
or scoping a change — get context from the graph before grepping or opening
source files. Re-ask freely (it's cheap) and reuse literal identifiers you
already have (symbol, error string, file name) as the query. New to this repo?
Run `trail map` first — a token-budgeted orientation (dir clusters, hubs,
hotspots), no LLM, no key.

- Run `trail ask "<your question>" --source` → ranked nodes with the relevant
  code spans inlined (each hit's ≤8-line crux by default; `--full` for whole
  definitions when the crux isn't enough). Match the tool to the task shape:
  for understanding or editing, the top node IS the answer — cite its
  `covers:` file:line spans and edit straight from `--source`. For
  exhaustive tasks ("every occurrence / every caller of this pattern"), ranked
  results are top-N, not complete — run `trail grep "<literal>"` instead
  (exhaustive over indexed files, grouped by enclosing symbol), falling back
  to raw `grep -rn` only for unindexed files.
- `trail skeleton <file>` → every definition's signature + span, ~10× cheaper
  than reading the file; use it to skim an API surface.
- `trail callers <symbol>` gives precomputed, exact edges — who calls this.
  Add `--direction out` for what it calls, or `--depth N` to walk
  transitively for the full blast radius. For structural questions, skip
  ranking and use this directly.
- Or browse: `.trail/cache/INDEX.md` lists every node; follow the links.
- Monorepos and folders of multiple repos rank fairly across sub-projects —
  hits carry `[scope/]` labels naming which one they're from. Narrow with
  `trail ask "<task>" --in <scope>/` once you know where you're working.

If a returned span is truncated ("+N more lines"), open the file at that exact
range before finalizing. Only open source files when a node genuinely lacks a
needed detail, and then at the exact file:line the node points to — never
re-read whole files.

After big code changes, refresh the graph with `trail build` (deterministic,
no API key, $0).
<!-- trail:end -->
