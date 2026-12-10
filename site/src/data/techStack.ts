import type { TechStackCategory } from '../types/site';

export const TECH_STACK_CATEGORIES: TechStackCategory[] = [
  {
    id: 'desktop-ui',
    title: { 'zh-Hant': '桌面介面與框架', en: 'Desktop UI & Framework' },
    description: {
      'zh-Hant': '原生 Windows 現代桌面介面、MVVM 資料繫結與內嵌瀏覽器宿主',
      en: 'Native modern Windows desktop shell, MVVM data binding, and embedded browser hosting',
    },
    items: [
      {
        name: 'WinUI 3',
        version: 'Windows App SDK 2.7',
        role: { 'zh-Hant': '原生硬體加速介面與三萬張卡片虛擬化列表', en: 'Native hardware-accelerated UI & virtualized 30k+ grid' },
      },
      {
        name: 'CommunityToolkit.Mvvm',
        version: '8.4',
        role: { 'zh-Hant': 'Source-generated ObservableProperty 與 RelayCommand', en: 'Source-generated ObservableProperty & RelayCommand' },
      },
      {
        name: 'CommunityToolkit.WinUI',
        version: '8.2',
        role: { 'zh-Hant': 'SettingsControls、Segmented 與集合視圖控制項', en: 'SettingsControls, Segmented & collection view controls' },
      },
      {
        name: 'Microsoft WebView2',
        version: '1.0',
        role: { 'zh-Hant': '由宿主統一提供執行期與 Profile 隔離的內嵌瀏覽器', en: 'Host-provided runtime & profile-isolated embedded browser' },
      },
    ],
  },
  {
    id: 'runtime-core',
    title: { 'zh-Hant': '執行環境與核心解析', en: 'Runtime & Core Parsing' },
    description: {
      'zh-Hant': '純 net10.0 核心邏輯與高效能二進位／JSON 序列化與密鑰保護',
      en: 'Pure net10.0 headless core with binary/JSON serialization and OS secret protection',
    },
    items: [
      {
        name: '.NET 10 / C#',
        version: 'net10.0',
        role: { 'zh-Hant': '主程式（windows10.0.26100.0）與零 UI 依賴核心庫', en: 'Windows host + zero-UI Core library (Nullable enabled)' },
      },
      {
        name: 'MessagePack',
        version: '3.1',
        role: { 'zh-Hant': '解析 Koikatsu 場景／角色／服裝卡片內嵌二進位結構', en: 'Decodes Koikatsu Scene/Character/Coordinate binary payloads' },
      },
      {
        name: 'System.Text.Json',
        role: { 'zh-Hant': '設定檔、卡片索引與插件快取原子持久化', en: 'Atomic persistence for config, indexes, and plugin caches' },
      },
      {
        name: 'Windows DPAPI',
        version: 'ProtectedData 10.0',
        role: { 'zh-Hant': 'CurrentUser 範圍加密插件 API Key 與 Clearance 密鑰', en: 'CurrentUser-scoped encryption for plugin keys & clearances' },
      },
    ],
  },
  {
    id: 'plugin-platform',
    title: { 'zh-Hant': '插件平台與邊界治理', en: 'Plugin Platform & Governance' },
    description: {
      'zh-Hant': 'ADR-005 雙層套件設計，確保外部站點變動不影響主程式穩定性',
      en: 'ADR-005 two-package platform isolating external site churn from the host',
    },
    items: [
      {
        name: 'SceneGallery.PluginSdk',
        version: '2.1',
        role: { 'zh-Hant': 'Compile-only 能力契約與 MSBuild 自動產生 plugin.json', en: 'Compile-only capability contracts & build-time plugin.json' },
      },
      {
        name: 'SceneGallery.PluginCore',
        version: '1.0',
        role: { 'zh-Hant': '單一載入共用機制（WebViewPage、Drain、RateLimiter、原子寫入）', en: 'Single-loaded shared mechanisms (WebViewPage, Drain, RateLimiter)' },
      },
      {
        name: 'AssemblyLoadContext',
        role: { 'zh-Hant': '插件相依隔離載入，同時強制 SDK／Core 綁定宿主唯一副本', en: 'Isolated plugin loading with unified host SDK/Core type identity' },
      },
      {
        name: '6 Independent Plugin Repos',
        role: { 'zh-Hant': 'Pixiv、Fanbox、Patreon、BepisDB、MegaLinks、GitHubReleaseUpdate', en: 'Pixiv, Fanbox, Patreon, BepisDB, MegaLinks & GitHubReleaseUpdate' },
      },
    ],
  },
  {
    id: 'quality-delivery',
    title: { 'zh-Hant': '測試、架構閘門與發佈', en: 'Testing, Arch Gates & Delivery' },
    description: {
      'zh-Hant': '離線自動化測試、可失敗的架構規則檢查與自動化建置管線',
      en: 'Offline automated tests, failable architecture checks, and CI/CD pipelines',
    },
    items: [
      {
        name: 'xUnit',
        version: '2.9',
        role: { 'zh-Hant': 'Core 無介面單元測試＋Windows 整合測試（2,190+* 測試案例）', en: 'Headless Core unit tests + Windows integration tests (2,190+* cases)' },
      },
      {
        name: 'NetArchTest.Rules',
        version: '1.3',
        role: { 'zh-Hant': '各插件強制驗證依賴方向、公開入口與型別歸屬', en: 'Enforces dependency direction, public API surface & layer boundaries' },
      },
      {
        name: 'MSIX & ReadyToRun',
        role: { 'zh-Hant': 'Single-Project 打包與 Release ReadyToRun 啟動加速', en: 'Single-project MSIX packaging & Release ReadyToRun AOT' },
      },
      {
        name: 'GitHub Actions & NuGet',
        role: { 'zh-Hant': '主程式建置、SDK/Core 套件發佈、Release 與本網站自動部署', en: 'App CI, SDK/Core package publishing, Releases & Pages deployment' },
      },
    ],
  },
];
