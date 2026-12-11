# 插件平台架構與決策

## 工作區與交接入口

六個插件（Bepis、Pixiv、Fanbox、GitHubReleaseUpdate、Patreon、MegaLinks）各有獨立工作目錄、版本、測試與發佈；Patreon 尚無 commit，MegaLinks 不是 git repo。主程式擁有 SDK 契約、Common 原始碼套件與工作區整合工具。新 agent 先讀當前 repo 的 AGENTS／ARCHITECTURE／HANDOFF，不以其他 repo 的歷史交接推論目前狀態。

套件版本：ADR-004（2026-09-26）接受 SDK 1.3.0；目前 `PluginSdk/SceneGallery.PluginSdk.csproj` 已是 1.7.0（AssemblyVersion 1.0.0.0），此文件的 ADR-001～004 記錄的是各自當時的決策與版本，不代表目前套件版本。2026-11-25 起進行 SDK 2.0 與共用 Core 的重寫，見 ADR-005；該重寫完成前，下方各 ADR 的「source-only Common」與「SDK 1.x」描述仍是目前出貨狀態。

| 元件 | 改動責任 |
| --- | --- |
| SDK | 跨插件資料／capability 契約，不加入 UI、HTTP、站點或儲存政策 |
| Common / Secrets | internal source-only 原語：限流、持久化、原子寫入、DPAPI、作業結束與 deadline |
| 插件入口 | SDK 適配與依賴組裝；保留目前公開名稱、constructor、能力及 metadata |
| Runtime／coordinator | 資源所有權、請求去重、generation、完整 producer 與 cache publish |
| Client／browser host | HTTP／JSON／WebView2 操作；可替換外部操作的窄接點 |
| Parser／policy／cache wrapper | 各供應商規則、schema、TTL、key、rating、tags；不能泛化進 Common |

## ADR-001：保留獨立插件與二進位契約（2026-09-22；SDK 套件版本由 ADR-004 更新）

SDK 精確版本保持 1.0.0，AssemblyVersion 1.0.0.0；插件排除 SDK runtime asset，由宿主 default AssemblyLoadContext 提供唯一型別身分。Common/Secrets 0.2.0 是 contentFiles Compile 原始碼套件，所有型別 internal，沒有 runtime DLL。Secrets 本次只同步家族版本，DPAPI 實作未改。

不建立通用 plugin base，不讓插件參考宿主／其他插件 project 或 sibling source。Pixiv 的兩個既有 public parser 是相容性承諾，不能為了「只有入口 public」刪掉。

## ADR-002：以完整 producer 擁有生命週期（2026-09-22）

```text
caller A ─ WaitAsync(A token) ─┐
                              ├─ shared producer ─ client → mapping → cache mutation
caller B ─ WaitAsync(B token) ─┘       │
                               runtime shutdown token

Dispose: close admission → cancel → drain within one deadline → begin execution cleanup
                                                               │
                         actual cleanup terminal + producer count zero → persistence dispose
```

`PluginOperationDrain.RunProducerAsync` 在 admission gate 計數；`Completion` 表示 execution 和 persistence 真正到達終態，可能晚於 Dispose 返回。關閉錯誤被記錄／觀察，不以清理例外掩蓋 producer 的原始結果。所有 owner callback 在計數鎖外。

`DisposalDeadline` 使用 TimeProvider 單調時間，一次 10 秒 budget 由所有等待共享。這是同步等待預算，無法搶占 COM、任意 callback、lock 競爭或磁碟 I/O。Fanbox cleanup 必須排到原 dispatcher；逾時不能改在 caller 執行緒 Close/DestroyWindow。不能把「停止等待」當作「資源已釋放」。

供應商特性保留在 local owner：Bepis 使用 cookie session generation/lease；Pixiv 使用 author generation + operation identity + staged-avatar promotion；Fanbox 保存完整 pending PostEntry，三鍵 metadata mutation 只標記一次 dirty。

## ADR-003：可以失敗的架構檢查（2026-09-22）

每個插件的既有 xUnit 專案使用 test-only NetArchTest.Rules 1.3.2，檢查明確型別集合。規則包含公開 API/capability、依賴方向、Common 不依賴 provider、policy/parser 不依賴 transport，並以 ordinary/static/async fixtures 證明能攔錯。禁止空集合假通過。

各 repo 的 Verify-Plugin 驗證 evaluated MSBuild metadata、正式輸出而非測試輸出、文件連結，Build 和 Release 都呼叫它。SDK DLL 在 test output 合法，在 plugin shipping output 不合法。不得以刪除規則／放寬 allowlist 取代相容性證據；有意改變邊界時新增 ADR、回歸測試與遷移說明。

文件和 CI 不能保證任意 agent 都遵守；它們提供可審查規則與可執行的回退防線。遠端 branch protection 未在本任務設定。

## ADR-004：接受 SDK 1.3.0 作為當前套件基線（2026-09-26）

宿主工作樹已有 SDK 1.3.0 的新增契約：`IPluginHost.Language` 與 `ITagDictionaryProvider`／`TagArticle`，供 Pixiv tag 資料使用。使用者決定保留這些既有變更；本次重構的套件、範例與插件驗證均以精確版本 1.3.0 為準。這是對 ADR-001 套件版本決策的更新，未改動其唯一 runtime assembly、compile-only 引用和獨立 repo 邊界。

SDK 的 `AssemblyVersion` 仍為 1.0.0.0，`Language` 有預設實作，新增 tag 能力為可選介面。套件驗證從 fresh local feed 編譯新增 API、檢查 restore graph 的精確版本；範例測試鎖定 public capability 及 assembly identity，各插件驗證須確認相同版本且正式輸出不複製 SDK DLL。這些檢查支援本機相容性評估；遠端 GitHub Packages 和 CI 尚須發布後驗證。

## ADR-005：SDK 2.0、獨立安裝的 Core、宿主擁有 profile（2026-11-25，已接受；M1 於 2026-11-25 驗收通過）

動機：ADR-001～004 之後，插件平台累積了歷史補丁。宿主 `PluginService` 以 11 個 `is` 分支分派能力，關閉為無期限的同步 `Dispose`，插件描述與更新網址靠 `AssemblyMetadata` 字串；Fanbox 與 Patreon 各帶一份約 380 行、去名稱後只差 3 行的 WebView2 host；三個插件各有一份 `PluginSettings.Load/Save`；宿主的 Cloudflare 挑戰流程把 `cf_clearance` 寫死。使用者決定不為這些保留相容層，改為整體重寫。

決定（使用者於 2026-11-25 確認）：

1. **Core 取代 source-only Common**：新增獨立安裝的共用 DLL，放 WebView2 host／shutdown、`PluginOperationDrain`、`DisposalDeadline`、`RateLimiter` 與磁碟快取持久化原語。宿主在 default context 先載入它，`PluginLoadContext.Load` 對 Core 與 SDK 一樣回傳 null 以維持唯一型別身分。插件宣告所需最低 Core 與 SDK 版本，缺少或過舊時顯示明確錯誤，不嘗試部分載入。這推翻 ADR-001 的「所有型別 internal、不含 runtime DLL」；原因是共用 WebView2 host 必須有單一實例與單一 profile 擁有者，不能再被編進各插件。
2. **SDK 2.0 為破壞性變更**：全部插件與範本同步重寫，宿主遇到 SDK 1.x 插件只顯示「請更新插件」，不保留轉接層。使用者資料不丟：設定檔與快取由一次性遷移讀取。
3. **宿主擁有 WebView2 profile**：profile 以 id 管理。Pixiv 與 Fanbox 預設共用 `pixiv-account`（Fanbox 本來就以 Pixiv 帳號登入），使用者可替某插件選獨立登入；Patreon、Bepis 各自獨立。
4. **邊界不變**：站點政策（解析、分級、tags、TTL、key）仍留在插件，Core 是服務庫，不是繼承基底；不讓插件參考宿主或其他插件的專案。

本 ADR 不改變：ADR-002 的完整 producer 生命週期與 ADR-003 的可失敗架構檢查，它們的規則改由 Core 與新的驗證 gate 延續。

待驗證／未決定：Pixiv 登入後要抓什麼額外資料；設定遷移失敗時的處理；profile 搬移的實機行為。這些在 M1 設計與 M3 以證據確認，不能以本 ADR 視為已決。

### M1 實作記錄（宿主側，2026-11-25）

M1 只落地宿主與契約，尚未改動任何插件；第 1 節的「缺少或過舊時顯示明確錯誤」在 M1 已可運作，因為 SDK 2.0 宿主會把安裝中的 SDK 1.x 插件標成「請更新插件」。

- **契約**：`PluginSdk/` 2.0.0（`AssemblyVersion` 2.0.0.0）。`IPlugin : IAsyncDisposable` 只有 `InitializeAsync(IPluginContext, CancellationToken)`，10 秒期限、期間不做 I/O。能力介面改為 `IArtworkSource`、`IAuthorSource`、`IAuthorPostSource`、`ITagDictionary`、`IReverseImageSearch`、`ILinkInspector`、`IUpdateSource`，共用 `IProviderCapability.ProviderId`。設定改為 `IPluginSettings.Define/ImportLegacy/Get/Set`，`PluginAction` 放進 context。刪除 `ICookieSetupProvider` 與 `IArtworkMetadataRefresher`。
- **plugin.json**：`PluginSdk/build/SceneGallery.PluginSdk.targets` 在插件建置時產生，內容為 id、name、version、assembly、entryType、requires（sdk／core）、description、update，以及 browserProfiles 與 legacyStorageNames。宿主只讀這個檔案，不再解 `AssemblyMetadata` 字串；缺 manifest 的舊插件以 metadata 判斷 SDK 版本並顯示原因。
- **Core**：`PluginCore/` 1.0.0，`net10.0-windows10.0.26100.0`，原語 `AtomicFileWriter`、`DebouncedDiskPersistence`、`DisposalDeadline`、`PluginOperationDrain`、`RateLimiter`、`DpapiSecretProtector`、`LegacyPluginSettingsReader`，加上 `WebViewPage`／`WebViewShutdown`（由 Fanbox 的 host 原樣搬入）。宿主自行編譯其中四個原語的原始碼而不參考 Core 組件，Core 執行時由 default ALC 載入；`PluginLoadContext.Load` 對 SDK 與 Core 都回傳 null。
- **宿主**：`Services/Plugins/` 拆成 `PluginCatalog`（探索與 manifest）、`CoreLoader`、`CapabilityRegistry`（`All<T>`／`ForProvider<T>`／`ForPlugin<T>`，拒絕重複 `ProviderId`，內建來源一律排在最後）、`PluginSettingsStore`（`host-settings.json`，Secret 以 DPAPI 儲存，`ImportLegacy` 只在宿主尚無設定檔時讀舊檔，讀取失敗保留舊檔並用預設值）、`BrowserProfileService`（`<appData>\Profiles\<id>`，lease 計數，`legacyFolder` 一次性搬移，搬不動就沿用舊資料夾）、`PluginContext`、`PluginLifecycle`（初始化與關閉各 10 秒期限）。`PluginService` 只留 UI 需要的清單、狀態、更新與 `PluginsChanged`。
- **移除**：`Services/CookieSetupDialogService.cs`、匯入頁的 cookie 前置檢查、三個語系的 `Import_CookieSetup` 資源。Bepis 的挑戰改由插件在自己的抓取流程內觸發登入視窗（M2 實作）。

### M3：SDK 2.1 登入狀態（2026-11-27）

- **契約（純新增）**：`PluginSdk/IAccountStatus.cs` 新增 `AccountSignInState { SignedIn, SignedOut, Unknown }`、`AccountStatus(State, DisplayName?)` 與 `IAccountStatus : IPluginCapability { string Slot; Task<AccountStatus> GetStatusAsync(CancellationToken) }`。每個 browser-profile slot 註冊一個；`DisplayName` 只供顯示，可為 null；無法判斷（無 WebView2 runtime、錯誤）回 `Unknown`。既有型別一律不變。
- **版本**：套件 `2.1.0`，`AssemblyVersion` 維持 `2.0.0.0`（整個 2.x 固定，見 [plugin-conventions](plugin-conventions.md) 的 SDK package consumption），所以 2.0 與 2.1 插件都綁到宿主唯一一份 SDK。小版本由 `plugin.json` 的 `requires.sdk` 對宿主 informational version 比較（`PluginService.CheckSdk`）：同 major 且 minor ≤ 宿主即載入，2.2 在 2.1 宿主被拒並說明「Update the app」。SDK 2.1 的建置目標寫入 `requires.sdk` `2.1`。
- **宿主**：`PluginService.AccountStatusSlotsFor`／`GetAccountStatusAsync`（經 `CapabilityRegistry.ForPlugin<IAccountStatus>` 依 Slot 比對，執行緒池呼叫、20 秒期限，例外、null、逾時都成為 `Unknown`，記錄只寫例外型別；呼叫端取消才拋 `OperationCanceledException`）。設定頁插件對話框在每個有回報者的 profile 列下顯示登入狀態與「重新檢查」，開啟時檢查、關閉時取消，插件動作按鈕執行完後重新檢查。
- **未驗證**：實際插件的 `IAccountStatus` 實作（Pixiv／Fanbox 等 sibling repo）與實機 UI 由後續工作處理。

## 新增插件與驗證

從 [MinimalPlugin](../templates/MinimalPlugin/ARCHITECTURE.md) 複製獨立 repo 骨架。它包含假來源、SDK adapter、純 parser、離線測試、CI、驗證腳本及繁中文件，不在主程式 compile glob 或正式發佈清單。HTTP、快取、Core、WebView2 只在需求出現時加入。SDK 2.0 起，插件必須設定 `SceneGalleryPluginId` 等屬性讓建置產生 `plugin.json`，且執行時需要宿主旁安裝 `Plugins\SceneGallery.PluginCore\`；`eng/Verify-Plugin.ps1` 兩者都會檢查。

單 repo：執行該 repo 的 `eng/Verify-Plugin.ps1`。多 repo 本地整合：在主程式執行 [Verify-PluginWorkspace](../eng/Verify-PluginWorkspace.ps1)。此工具只做 local-feed 打包、各 repo fresh restore/test/產物驗證、範例與正式 loader probe；不改 Git、不部署、不發布。它目前仍只列四個插件 repo，等 M2 把六個插件改到 SDK 2.0 後再一併更新。

Loader probe 使用正式 PluginLoadContext，檢查 reflection discovery、capabilities、default-context SDK identity 和無參數建立/Dispose；不代表已驗證登入、API、真實 browser challenge 或 UI。

## 信任模型（Trust Model）

`PluginLoadContext`（`AssemblyLoadContext`）的用途是**依賴隔離與維持共享契約的唯一型別身分**，並**不是安全沙盒（Security Sandbox）**。所有已載入的插件組件都在主程式同一進程中以目前 Windows 使用者的完整權限執行。

宿主提供的機制（如 DPAPI 密鑰儲存、獨立的 WebView2 profile 目錄與 SDK/Core 版本相容檢查）僅用於避免受信任插件之間互相干擾，無法隔離惡意程式碼。使用者必須僅從可信來源安裝插件，並已在文件與設定頁明確警示此風險。

完整交接與尚未驗證範圍：[plugin-refactor-handoff](plugin-refactor-handoff.md)。
