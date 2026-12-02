# 主程式開發與架構準則（App Engineering Conventions）

本文件規範 `KoikatsuSceneGallery`（WinUI 3 主專案與 `KoikatsuSceneGallery.Core`）的強制開發準則。所有參與開發的 AI 代理在修改主程式任何程式碼前，必須閱讀並遵守以下規則；外掛、SDK 與 Core 套件相關規範另見 [plugin-conventions.md](plugin-conventions.md)。

---

## 1. 全域對話框協調（`IDialogService` / `DialogGate`）

- **Rule**：嚴禁在任何頁面、控制項、ViewModel 或 Helper 直接呼叫 `ContentDialog.ShowAsync()`。全專案唯一允許裸呼 `dialog.ShowAsync()` 的位置為 `Services/Infrastructure/DialogService.cs`。所有對話框一律透過 DI 注入的 `IDialogService.ShowAsync(dialog, operation, ct)` 開啟，並安全處理 `null` 回傳值（代表重入拒絕、已取消、無 `XamlRoot` 或捕捉到 `COMException`）。`DialogGate` 與 `DialogService` 內不可使用 `ConfigureAwait(false)`，必須維持 UI 執行緒親和性。
- **Why**：WinUI 3 在單一視窗中同時開啟兩個 `ContentDialog` 會擲出未處理的 `COMException` 導致整個應用程式閃退。透過 `DialogGate`（`SemaphoreSlim(1, 1)` + `AsyncLocal` 重入防護）序列化呈現並統一記錄錯誤，才能根除對話框重疊崩潰。
- **Check**：執行 `rg -n "\.ShowAsync\(" . -g "*.cs" -g "!bin/**" -g "!obj/**"`，確認除了 `DialogService.cs` 之外沒有任何直接呼叫 `ContentDialog.ShowAsync()` 的程式。

## 2. 推播式全域背景活動（`IBackgroundActivityCenter`）

- **Rule**：任何耗時背景工作（圖庫掃描、壓縮檔解壓、線上匯入分析與執行、Zipmod 規劃與安裝、本地匯入、圖庫結構遷移、作者與作品重抓、啟動器遊戲執行與健康檢查等）都必須透過 DI 注入的 `IBackgroundActivityCenter.Begin(id, title, cancel, detail, progress)` 建立 `using` scope，並以 `Report(detail, progress)` 回報進度。`MainWindow.Activity.cs` 僅能作為 `IBackgroundActivityCenter.Changed` 的純消費者；嚴禁在其中新增硬編碼的服務事件拉取訂閱或未具名、無法退訂的匿名委派。所有可取消工作必須接受並檢查 `CancellationToken`（包含壓縮檔串流解壓等分塊 I/O，取消時須刪除半成品並保留已完成項目紀錄）。`BackgroundActivityCenter` 的 `Changed` 事件必須在 lock 外觸發，禁止在鎖內執行外部回呼。
- **Why**：由服務主動推播生命週期可消除 UI 層與個別 ViewModel 的耦合，並修補關窗時的事件訂閱洩漏；lock 外發送事件可防止訂閱者回呼 `Snapshot()` 時發生死鎖。
- **Check**：確認新增背景流程時注入 `IBackgroundActivityCenter` 並正確釋放 scope；可取消流程在傳入已取消或執行中取消的 `CancellationToken` 時會乾淨中止且不遺留損壞檔案。

## 3. 生命週期、優雅關閉與取消（`ShutdownCoordinator` / `AppLifetime` / `AsyncOperationDrain`）

- **Rule**：任何持有寫入佇列、長時背景任務或系統資源（`FileSystemWatcher`、`Timer`、`SemaphoreSlim`、`Process` 等）的服務，必須實作 `StopAsync()` / `FlushAsync()` 與 `IDisposable`，並於 `App.xaml.cs` 註冊為 `ShutdownCoordinator` 的 `ShutdownParticipant`（或於 `MainWindow.Closed` 明確呼叫 `Dispose()`）。進行中的非同步工作必須以 `AsyncOperationDrain` 追蹤；`StopAsync()` 必須先同步標記停止、立即拒絕新進請求，再等待既有工作排空。活動終態發布（例如 `Phase = Completed/Stopped`）必須在資源與 `CancellationTokenSource` 釋放（`End(cts)`）之後執行。啟動期背景任務一律傳入 `App.AppShutdownToken`（`AppLifetime.ShutdownToken`）；`MainWindow.Closed` 僅呼叫 `SignalShutdown()`，不得提前 `Dispose` `AppLifetime` 的 CTS。
- **Why**：未納入關閉協調的背景寫入或服務會在關窗時被強制截斷導致資料遺失，或留下未釋放的監聽器與計時器；先發布完成狀態才 `End(cts)` 會讓緊接著啟動的後續操作（如還原）被舊狀態誤擋；提前釋放全域 CTS 會使仍在收尾的背景工作拋出 `ObjectDisposedException`。
- **Check**：檢查新服務的資源釋放與 `App.xaml.cs` 中的 `ShutdownCoordinator` 註冊清單及 `MainWindow.Closed` 清理邏輯，並確保有對應的關閉排空測試。

## 4. 原子寫入與高頻存檔防抖（`AtomicFileReplace` / `AtomicJsonFile` / `AsyncDebouncedSaver`）

- **Rule**：所有設定、狀態與中繼資料的整檔替換寫入，一律使用 `KoikatsuSceneGallery.Core` 的 `AtomicFileReplace`（或其包裝 `AtomicJsonFile`、`AtomicTextFile`），採用 GUID 暫存檔 + `WriteThrough` / `Flush(flushToDisk: true)` + 對暫時性 `IOException` / `UnauthorizedAccessException` 的退避重試；禁止手寫固定 `*.tmp` 檔名或無重試 `File.Move`。高頻異動（例如設定 setter、卡片使用紀錄、重抓進度與批次狀態更新）一律透過 `AsyncDebouncedSaver` 合併防抖與批次落盤，並銜接 `ShutdownCoordinator` 的 `FlushAsync()`；禁止在背景服務中使用 `.GetAwaiter().GetResult()` 同步阻塞寫檔。`PluginCore/` 屬外掛共用契約，非明確要求不得修改；相關變動另遵守 [plugin-conventions.md](plugin-conventions.md)。
- **Why**：Windows 上常因防毒掃描、索引服務或剛關閉的檔案控制代碼造成短暫檔案鎖定或 delete-pending；固定 `.tmp` 與無重試 `File.Move` 極易失敗或毀損資料，而未合併的高頻整檔重寫會造成嚴重的磁碟 I/O 放大與卡頓。
- **Check**：執行 `rg -n "GetAwaiter\(\)\.GetResult\(\)" Services ViewModels` 與 `rg -n "\.tmp" Services KoikatsuSceneGallery.Core`，確認無新增同步阻塞存檔或固定暫存檔寫法。

## 5. Core / ViewModel / UI 分層與非同步事件安全

- **Rule**：`KoikatsuSceneGallery.Core` 與純 `net10.0` 可測試基礎設施不得引用任何 `Microsoft.UI.*`、`Windows.*`、`UiText` 或 `App.Services`；凡可放入 Core 或無 UI 依賴的服務與基礎設施，應保持純淨以便 `KoikatsuSceneGallery.Tests` 直接離線單元測試。`*.xaml.cs` 與 `Controls/*.cs` 必須保持薄層，業務狀態與磁碟 I/O 應放在 ViewModel / Service，嚴禁在 UI 執行緒執行同步磁碟 I/O。所有 `async void` UI 事件處理器必須以 `Helpers/Shell/UiEventGuard.Run(logger, operation, ...)` 包裝；fire-and-forget 任務必須以 `Helpers/Shell/TaskExtensions.Observe(logger, operation)` 觀察例外，禁止裸 `_ = FooAsync()` 或靜默吞錯的 `.ContinueWith`。視窗與頁面的事件訂閱必須於 `Closed` / `OnNavigatedFrom` 成對退訂，且 `DispatcherQueue.TryEnqueue` 回呼內必須再次檢查元件是否已釋放或離開。
- **Why**：乾淨的相依方向才能讓核心排程、原子寫入與狀態邏輯在無須啟動 WinUI 視窗的環境下被快速、穩定地單元測試；未受保護的 `async void` 與未觀察的 Task 會導致無聲失敗或程式崩潰。
- **Check**：確認新增至 Core 或被 `KoikatsuSceneGallery.Tests.csproj` `<Compile Include=...>` 連結的檔案沒有 UI 命名空間引用，且 UI 事件處理器均有守衛與成對退訂。

## 6. 在地化三語同步與檔案換行符

- **Rule**：新增、修改或刪除任何 UI 文字、`x:Uid` 或訊息格式化鍵值時，必須同步更新 `Strings/en-US/Resources.resw`、`Strings/zh-Hant/Resources.resw` 與 `Strings/zh-Hans/Resources.resw`，不得出現缺鍵、重複鍵、空值或未使用的孤立鍵（受 `ResourceParityTests` 強制驗證）。專案文字檔一律維持 CRLF（`\r\n`）換行格式，提交前須檢查並修正任何 LF-only 漂移。
- **Why**：`ResourceParityTests` 會於單元測試階段直接阻擋三語鍵值不一致；不一致的換行符則會污染 `git diff`，讓審閱與合併困難。
- **Check**：跑通 `ResourceParityTests`（含於 `KoikatsuSceneGallery.Tests`），並在提交前確認變更檔案皆為 CRLF。

## 7. 測試品質與提交前檢核清單

- **Rule**：新增基礎設施、調整調度流程或修補競態條件，必須補齊離線單元測試（`KoikatsuSceneGallery.Tests`）或整合測試（`KoikatsuSceneGallery.IntegrationTests`）；測試不得依賴檔案列舉或並行工作的非決定性執行順序（應使用計數器或明確同步原語）。每次完成階段性開發，必須按關注點拆分為乾淨、獨立的 commit，不得將不相關變更混入同一個 commit，且完成以下全套驗證後方可宣稱完成或提交：
  1. `rg -n "\.ShowAsync\(" . -g "*.cs" -g "!bin/**" -g "!obj/**"`（確認僅 `Services/Infrastructure/DialogService.cs` 裸呼 `dialog.ShowAsync()`）
  2. `rg -n "GetAwaiter\(\)\.GetResult\(\)" Services ViewModels`（確認無新增同步阻塞寫檔或等待）
  3. `dotnet build KoikatsuSceneGallery.sln -p:Platform=x64 -p:BuildLocalPlugins=false`（必須 0 錯誤）
  4. `dotnet test KoikatsuSceneGallery.Tests/KoikatsuSceneGallery.Tests.csproj`（全數通過）
  5. `dotnet test KoikatsuSceneGallery.IntegrationTests/KoikatsuSceneGallery.IntegrationTests.csproj`（**不可加** `-p:Platform=x64`，全數通過）
  6. `trail build`（結構性改動後更新 repo context graph）
- **Why**：唯讀規範若沒有可執行的測試與命令門檻把關，很容易在後續迭代中退化；拆分獨立 commit 則確保每次變更都可單獨審閱與回滾。
- **Check**：貼出實際執行後的編譯與測試數據（禁止憑記憶推斷或未重跑即宣稱通過）。
