# 最小插件範例

此目錄可複製為獨立 repository。它只查本地假資料：`example_42` 對應 Example Author，不會連線或寫使用者資料。

依賴方向：ExamplePlugin → ExampleAuthorSource → ExampleAuthorService → FakeAuthorSource；ExampleAuthorSource → ExampleFolderParser。ExamplePlugin 是組裝根（SDK 入口），在 `InitializeAsync` 把能力物件 `Register` 給宿主；Parser 純函式；唯一 public type 是 SDK 入口，其他型別 internal。無背景 producer，所以不引入不需要的生命週期框架。

| 擴充需求 | 位置 |
| --- | --- |
| 修改檔名／資料夾規則 | [ExampleFolderParser](ExampleFolderParser.cs) |
| API 與 mapping | [ExampleAuthorService / FakeAuthorSource](ExampleAuthorService.cs) |
| SDK capability、組裝／所有權 | [ExamplePlugin](ExamplePlugin.cs) |
| 離線驗證 | [ExamplePluginTests](SceneGallery.Plugin.Example.Tests/ExamplePluginTests.cs) |

建立第五個插件時同步更名 assembly、namespace、plugin Name、ProviderId、測試 project 和 InternalsVisibleTo；定義自己的資料格式與失敗政策。新增公開能力須加 signature/capability baseline 和對应回歸測試。不要複製其他站點的 Cookie、TTL、retry 政策。

SDK 2.1.0 必須 ExcludeAssets=runtime、PrivateAssets=all（AssemblyVersion 整個 2.x 固定為 2.0.0.0，由宿主載入唯一一份）。SDK 2.1 的建置目標會把 `plugin.json` 的 `requires.sdk` 寫成 2.1，只有 SDK 2.1 以上的宿主會載入；範例沒有用到 2.1 新增的 `IAccountStatus`。csproj 的 `SceneGalleryPluginId` 等屬性由 SDK 的建置目標產生 `plugin.json`，宿主靠它辨識插件、版本與 Core 需求；沒有 manifest 的 DLL 一律視為不相容。需要共用程式時引用 `SceneGallery.PluginCore`（同樣 ExcludeAssets=runtime、PrivateAssets=all），Core 由使用者另行安裝在 `Plugins\SceneGallery.PluginCore\`，插件輸出不得攜帶它。範例未列入主程式編譯或插件發佈清單。

架構改動先記錄決策、相容性與對應測試；所有驗證走 [Verify-Plugin](eng/Verify-Plugin.ps1)。
