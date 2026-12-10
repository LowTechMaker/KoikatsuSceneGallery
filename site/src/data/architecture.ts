import type { ArchLayer, ArchNode, DataFlow } from '../types/site';

export const ARCH_LAYERS: ArchLayer[] = [
  {
    id: 'presentation',
    order: 1,
    label: { 'zh-Hant': '展示層 Presentation', en: 'Presentation Layer' },
    subtitle: {
      'zh-Hant': 'WinUI 3 頁面、MVVM ViewModel 與單一對話框排程',
      en: 'WinUI 3 Pages, MVVM ViewModels & Single-Modal Orchestration',
    },
    accent: 'sky',
  },
  {
    id: 'application',
    order: 2,
    label: { 'zh-Hant': '應用服務層 Application Services', en: 'Application Services' },
    subtitle: {
      'zh-Hant': '卡片引擎、縮圖管線、交易式匯入、Mod／啟動器與韌性基礎設施',
      en: 'Card Engine, Thumbnail Pipeline, Transactional Import, Mods & Resilience',
    },
    accent: 'indigo',
  },
  {
    id: 'core',
    order: 3,
    label: { 'zh-Hant': '純領域核心 Pure Core (net10.0)', en: 'Pure Domain Core (net10.0)' },
    subtitle: {
      'zh-Hant': '零 UI 依賴的卡片解析、內容雜湊身分與可離線單元測試規則',
      en: 'Zero-UI Card Parsers, Content-Hash Identity & Headless Unit-Testable Rules',
    },
    accent: 'emerald',
  },
  {
    id: 'plugins',
    order: 4,
    label: { 'zh-Hant': '插件平台 Plugin Platform (ADR-005)', en: 'Plugin Platform (ADR-005)' },
    subtitle: {
      'zh-Hant': 'SDK 2.x 契約、共用 PluginCore、宿主擁有 WebView2 Profile 與隔離 ALC',
      en: 'SDK 2.x Contracts, Shared PluginCore, Host-Owned WebView2 Profiles & Isolated ALCs',
    },
    accent: 'amber',
  },
];

export const ARCH_NODES: ArchNode[] = [
  {
    id: 'winui-shell',
    layer: 'presentation',
    title: { 'zh-Hant': 'WinUI 3 Shell 與頁面', en: 'WinUI 3 Shell & Pages' },
    shortTag: 'Pages / Controls',
    summary: {
      'zh-Hant': '承載啟動器、三萬張卡片圖片牆、匯入審核、作者／標籤雲與設定頁，僅消費 ViewModel 狀態與背景活動推播。',
      en: 'Hosts Launcher, 30k+ card Gallery, Import Review, Authors/TagCloud, and Settings; strictly consumes ViewModel state and activity feeds.',
    },
    responsibilities: {
      'zh-Hant': [
        '分批載入 30,000+ 卡片（首屏 200 張，後續每批 1,000 張讓出 UI 執行緒）',
        '所有彈窗一律經由 DI IDialogService / DialogGate 排隊，避免 WinUI 雙開閃退',
        '透過 IBackgroundActivityCenter 統一接收耗時／可取消背景工作進度',
      ],
      en: [
        'Progressive gallery hydration (200 first-screen cards, then 1,000-card UI-yielding batches)',
        'All modals serialized through DI IDialogService / DialogGate to prevent WinUI re-entrancy crashes',
        'Passive consumer of IBackgroundActivityCenter for all long-running/cancelable work',
      ],
    },
    keyFiles: [
      'MainWindow.xaml.cs',
      'Pages/GalleryPage.xaml.cs',
      'Pages/ImportPage.xaml.cs',
      'Services/Infrastructure/DialogService.cs',
    ],
    connectsTo: ['library-engine', 'thumbnail-pipeline', 'import-pipeline', 'mod-launcher'],
  },
  {
    id: 'mvvm-viewmodels',
    layer: 'presentation',
    title: { 'zh-Hant': 'MVVM ViewModels 與狀態協調', en: 'MVVM ViewModels & State' },
    shortTag: 'CommunityToolkit.Mvvm',
    summary: {
      'zh-Hant': '封裝篩選、分組、匯入審核工作區與作者指派狀態，部分純邏輯直接納入 net10.0 單元測試。',
      en: 'Encapsulates filtering, grouping, import review workspaces, and author assignments; pure view-models are compiled into net10.0 unit tests.',
    },
    responsibilities: {
      'zh-Hant': [
        'ImportReviewWorkspace / ImportBoard 管理批次匯入審核、衝突與復原歷史',
        'UiEventGuard 與 .Observe() 確保 async void 與背景任務例外不靜默遺失',
        '三語資源鍵（en-US / zh-Hant / zh-Hans）由 ResourceParityTests 驗證對齊',
      ],
      en: [
        'ImportReviewWorkspace / ImportBoard manage batch review, conflicts, and edit history',
        'UiEventGuard & .Observe() guard async void handlers and fire-and-forget tasks',
        'Trilingual resources (en-US / zh-Hant / zh-Hans) verified by ResourceParityTests',
      ],
    },
    keyFiles: [
      'ViewModels/ImportReviewWorkspace.cs',
      'ViewModels/LauncherViewModel.cs',
      'Services/Infrastructure/DialogGate.cs',
    ],
    connectsTo: ['library-engine', 'import-pipeline', 'mod-launcher'],
  },
  {
    id: 'library-engine',
    layer: 'application',
    title: { 'zh-Hant': '收藏庫與卡片索引引擎', en: 'Library & Card Index Engine' },
    shortTag: 'Library / Card / Metadata',
    summary: {
      'zh-Hant': '以檔案大小與寫入時間做增量掃描，免重開未變動 PNG；將作者、標籤、評分與遊玩紀錄綁定於內容雜湊。',
      en: 'Incremental scanning via file size + last-write timestamp avoids re-reading unchanged PNGs; binds authors, tags, ratings, and usage to content hash.',
    },
    responsibilities: {
      'zh-Hant': [
        '目錄一次列舉比對 File Stamp，未異動檔案直接沿用索引',
        '支援依作者、標籤、貼文、評分與分組多維度即時切面篩選',
        'TagCloud 與 PostMetadataMapper 串接外部來源元資料與雙語標籤字典',
      ],
      en: [
        'Single directory enumeration against cached file stamps skips unchanged files',
        'Multi-dimensional filtering by author, tag, post, rating, and dynamic grouping',
        'TagCloud & PostMetadataMapper link external source metadata and tag dictionaries',
      ],
    },
    keyFiles: [
      'Services/Library/',
      'Services/Card/CardGroupingService.cs',
      'Services/Metadata/',
      'Services/TagCloud/TagArticleStore.cs',
    ],
    connectsTo: ['core-library', 'infra-resilience', 'plugin-runtime'],
  },
  {
    id: 'thumbnail-pipeline',
    layer: 'application',
    title: { 'zh-Hant': '捲動感知縮圖排程管線', en: 'Scroll-Aware Thumbnail Pipeline' },
    shortTag: 'ThumbnailPriorityScheduler',
    summary: {
      'zh-Hant': '明確區分「滑動中」與「靜止 140ms 後」兩種狀態，搭配雙車道優先佇列與並發上限，確保三萬張卡片滑動不掉幀。',
      en: 'Separates scrolling (cache-only) from 140ms idle settle (decode upgrade) with dual visible/prefetch lanes and concurrency caps for smooth 30k+ scrolling.',
    },
    responsibilities: {
      'zh-Hant': [
        '滑動期間僅以 4 條輕量工作讀取既有快取，完全不觸發原始 PNG 解碼',
        '手停 140ms 後升級為解碼模式（上限 2 並發、佇列 128），保護硬碟隨機讀取',
        '可見車道永遠優先於預載車道，滑出視窗即取消過期工作，解碼完成才淡入',
      ],
      en: [
        'During scroll: 4 lightweight cache-only workers read existing thumbnails without touching raw PNGs',
        'After 140ms settle: upgrades to capped decode (max 2 concurrent, 128 queue) to protect random disk I/O',
        'Visible lane preempts prefetch lane; off-screen requests cancel immediately and fade in only when decoded',
      ],
    },
    keyFiles: [
      'Services/Thumbnails/ThumbnailPriorityScheduler.cs',
      'docs/thumbnail-flow-extraction.md',
      'docs/crash-2026-09-06.md',
    ],
    connectsTo: ['core-library', 'infra-resilience'],
  },
  {
    id: 'import-pipeline',
    layer: 'application',
    title: { 'zh-Hant': '交易式批次匯入管線', en: 'Transactional Import Pipeline' },
    shortTag: 'Inspect → Resolve → Commit',
    summary: {
      'zh-Hant': '將拖放匯入拆為本機檢驗、遠端來源反查、路徑決策與原子提交四階段，支援內容雜湊去重與整批失敗回滾。',
      en: 'Splits drag-and-drop import into local inspection, remote plugin lookup, destination resolution, and rollbackable batch commit.',
    },
    responsibilities: {
      'zh-Hant': [
        'ImportInspectionService 以卡片內容雜湊識別重複，不受改名或預覽圖重壓縮影響',
        'ImportRemoteLookupService 透過插件能力反查作者、作品、分級與標籤',
        'ImportCommitService 將整批搬檔視為單一交易，中途失敗自動回滾不留半成品',
      ],
      en: [
        'ImportInspectionService deduplicates by card payload hash regardless of filename or re-encoded preview',
        'ImportRemoteLookupService queries plugins for author, artwork, rating, and tags',
        'ImportCommitService executes batch file operations transactionally with full rollback on failure',
      ],
    },
    keyFiles: [
      'Services/Import/ImportInspectionService.cs',
      'Services/Import/ImportRemoteLookupService.cs',
      'Services/Import/ImportDestinationResolver.cs',
      'Services/Import/ImportCommitService.cs',
    ],
    connectsTo: ['core-library', 'plugin-runtime', 'infra-resilience'],
  },
  {
    id: 'mod-launcher',
    layer: 'application',
    title: { 'zh-Hant': 'Mod 相依檢查與啟動器', en: 'Mod Verifier & Game Launcher' },
    shortTag: 'Mods / Launcher / Studio',
    summary: {
      'zh-Hant': '比對卡片 ZIPMOD 需求與本機安裝清單（驗證完成前顯示「檢查中」不誤報），並支援一鍵啟動對應遊戲與 Studio。',
      en: 'Matches card ZIPMOD dependencies against verified local installs (showing "checking" until verified) and launches target game/Studio builds.',
    },
    responsibilities: {
      'zh-Hant': [
        '掃描本機已裝 ZIPMOD 並與卡片內嵌相依清單交叉比對，開遊戲前即知缺件',
        'LauncherService 管理遊戲版本路徑、工具列與一鍵載入場景',
        'StudioCompanion 協作遊戲內選卡器與外部生態工具',
      ],
      en: [
        'Cross-references embedded card ZIPMOD lists against local installs before launching the game',
        'LauncherService manages game profiles, tools, and one-click scene launches',
        'StudioCompanion integrates with external in-game picker and studio workflows',
      ],
    },
    keyFiles: [
      'Services/Mods/',
      'Services/ModUpdates/',
      'Services/Launcher/LauncherService.cs',
      'Services/StudioCompanion/',
    ],
    connectsTo: ['core-library', 'infra-resilience'],
  },
  {
    id: 'infra-resilience',
    layer: 'application',
    title: { 'zh-Hant': '原子寫入與優雅關閉基礎設施', en: 'Atomic I/O & Graceful Shutdown' },
    shortTag: 'Infrastructure',
    summary: {
      'zh-Hant': '提供 GUID 暫存檔＋WriteThrough＋退避重試原子寫檔、防抖存檔器與 ShutdownCoordinator，確保關窗或防毒鎖檔不毀損資料。',
      en: 'Provides GUID temp + WriteThrough + retry atomic writes, debounced savers, and ShutdownCoordinator so closing or AV locks never corrupt state.',
    },
    responsibilities: {
      'zh-Hant': [
        'AtomicFileWriter / AtomicJsonFile 取代裸 File.Move，防範半截檔寫入',
        'AsyncDebouncedSaver 合併高頻寫盤並接軌關閉期 FlushAsync()',
        'AsyncOperationDrain 與 ShutdownCoordinator 在關窗前等待進行中任務安全收尾',
      ],
      en: [
        'AtomicFileWriter / AtomicJsonFile eliminate partial writes and transient AV lock failures',
        'AsyncDebouncedSaver coalesces high-frequency writes and flushes cleanly on shutdown',
        'AsyncOperationDrain & ShutdownCoordinator drain in-flight tasks before disposing resources',
      ],
    },
    keyFiles: [
      'PluginCore/AtomicFileWriter.cs',
      'PluginCore/DebouncedDiskPersistence.cs',
      'Services/Infrastructure/',
    ],
    connectsTo: ['core-library'],
  },
  {
    id: 'core-library',
    layer: 'core',
    title: { 'zh-Hant': 'KoikatsuSceneGallery.Core', en: 'KoikatsuSceneGallery.Core' },
    shortTag: 'Pure net10.0',
    summary: {
      'zh-Hant': '不引用任何 WinUI／Windows Runtime 的純 .NET 10 類別庫，封裝 Koikatsu PNG／MessagePack 卡片解析與核心領域模型。',
      en: 'Pure net10.0 library with zero WinUI/WinRT references; implements Koikatsu PNG/MessagePack card parsing and core domain models.',
    },
    responsibilities: {
      'zh-Hant': [
        '直接解析 PNG 附加區塊與 MessagePack 資料，辨識場景／角色／服裝卡與外掛需求',
        '以卡片內容計算穩定 Content Hash，作為去重、評分與遊玩紀錄的唯一身分',
        '可在無視窗環境高速執行數百個 xUnit 核心單元測試',
      ],
      en: [
        'Parses PNG trailing blocks & MessagePack payloads to detect Scene/Character/Coordinate cards & mods',
        'Computes stable content-hash identity so dedup, ratings, and history survive renames/moves',
        'Runs hundreds of headless xUnit unit tests without initializing WinUI',
      ],
    },
    keyFiles: [
      'KoikatsuSceneGallery.Core/KoikatsuSceneGallery.Core.csproj',
      'KoikatsuSceneGallery.Core/Models/',
      'KoikatsuSceneGallery.Core/Services/',
    ],
    connectsTo: [],
  },
  {
    id: 'plugin-runtime',
    layer: 'plugins',
    title: { 'zh-Hant': '宿主插件執行期與契約 (SDK 2.x)', en: 'Host Plugin Runtime & SDK 2.x' },
    shortTag: 'PluginSdk / Services/Plugins',
    summary: {
      'zh-Hant': '透過 plugin.json 探索插件，於 default ALC 提供唯一 SDK 型別身分，並統一管理能力註冊、DPAPI 密鑰與 10 秒生命週期期限。',
      en: 'Discovers plugins via plugin.json, enforces single default-ALC SDK type identity, and centralizes capabilities, DPAPI secrets, and 10s lifecycle deadlines.',
    },
    responsibilities: {
      'zh-Hant': [
        'PluginCatalog 讀取建置期產生的 plugin.json，驗證 requires.sdk / requires.core 版本相容性',
        'CapabilityRegistry 管理 IArtworkSource、IAuthorSource、ITagDictionary、IAccountStatus 等能力',
        'PluginSettingsStore 統一讀寫 host-settings.json 並以 CurrentUser DPAPI 保護密鑰',
        'BrowserProfileService 以 lease 計數管理宿主擁有的 WebView2 Profile（如共享 pixiv-account）',
      ],
      en: [
        'PluginCatalog reads build-generated plugin.json and validates requires.sdk / requires.core',
        'CapabilityRegistry indexes IArtworkSource, IAuthorSource, ITagDictionary, IAccountStatus, etc.',
        'PluginSettingsStore persists host-settings.json with CurrentUser DPAPI secret protection',
        'BrowserProfileService manages host-owned WebView2 profile leases (e.g. shared pixiv-account)',
      ],
    },
    keyFiles: [
      'PluginSdk/SceneGallery.PluginSdk.csproj',
      'PluginSdk/IAccountStatus.cs',
      'Services/Plugins/',
    ],
    connectsTo: ['plugin-core', 'external-plugins'],
  },
  {
    id: 'plugin-core',
    layer: 'plugins',
    title: { 'zh-Hant': 'SceneGallery.PluginCore (1.0)', en: 'SceneGallery.PluginCore (1.0)' },
    shortTag: 'Shared Mechanisms DLL',
    summary: {
      'zh-Hant': '獨立安裝並於 default ALC 單一載入的共用機制庫，只放跨插件機制原語，絕不混入任何站點解析政策。',
      en: 'Separately installed mechanism library loaded once in default ALC; provides shared primitives without any site-specific scraping or policy.',
    },
    responsibilities: {
      'zh-Hant': [
        'WebViewPage / WebViewShutdown 提供具 UI/COM 執行緒親和性的共享瀏覽器宿主',
        'PluginOperationDrain 與 DisposalDeadline (10s) 確保共享 producer 完整收尾後才釋放持久化資源',
        'RateLimiter、AtomicFileWriter、DebouncedDiskPersistence、DpapiSecretProtector',
      ],
      en: [
        'WebViewPage / WebViewShutdown provide thread-affine shared WebView2 hosting & clean teardown',
        'PluginOperationDrain & DisposalDeadline (10s) drain shared producers before disposing persistence',
        'RateLimiter, AtomicFileWriter, DebouncedDiskPersistence & DpapiSecretProtector',
      ],
    },
    keyFiles: [
      'PluginCore/SceneGallery.PluginCore.csproj',
      'PluginCore/AtomicFileWriter.cs',
      'PluginCore/DisposalDeadline.cs',
    ],
    connectsTo: ['external-plugins'],
  },
  {
    id: 'external-plugins',
    layer: 'plugins',
    title: { 'zh-Hant': '獨立插件生態（6 個隔離 Repo）', en: 'External Plugins (6 Isolated Repos)' },
    shortTag: 'Isolated AssemblyLoadContext',
    summary: {
      'zh-Hant': 'Pixiv、Fanbox、Patreon、BepisDB、MegaLinks 與 GitHubReleaseUpdate 各自獨立版控與 NetArchTest 驗證，僅保留站點解析與政策。',
      en: 'Pixiv, Fanbox, Patreon, BepisDB, MegaLinks, and GitHubReleaseUpdate live in independent repos with NetArchTest gates and compile-only SDK/Core refs.',
    },
    responsibilities: {
      'zh-Hant': [
        '於隔離 PluginLoadContext 載入；對 SDK、Core 與 WebView2 回傳 null 以綁定宿主唯一副本',
        '各自封裝站點 API／HTML 解析、TTL 快取、分級映射與挑戰流程（例如 Bepis Cloudflare）',
        '每個 repo 皆具備 NetArchTest 架構測試與離線 Verify-Plugin.ps1 驗證閘門',
      ],
      en: [
        'Loaded in isolated PluginLoadContext; resolves SDK, Core & WebView2 from host default ALC',
        'Encapsulate site parsers, cache TTL, rating rules, and auth/challenge flows (e.g. Bepis Cloudflare)',
        'Each repo enforces NetArchTest architectural boundaries and offline Verify-Plugin.ps1 gates',
      ],
    },
    keyFiles: [
      'PixivAuthorsPlugin',
      'FanboxWebView2Plugin',
      'PatreonPlugin',
      'BepisDbPlugin',
      'MegaLinksPlugin',
      'GitHubReleaseUpdatePlugin',
    ],
    connectsTo: [],
  },
];

export const DATA_FLOWS: DataFlow[] = [
  {
    id: 'flow-scan-thumb',
    code: 'FLOW 01',
    title: {
      'zh-Hant': '三萬張卡片增量掃描與縮圖管線',
      en: '30k+ Incremental Scan & Thumbnail Pipeline',
    },
    subtitle: {
      'zh-Hant': '滑動期「少做事」＋檔案時間戳跳過＋雙車道優先排程',
      en: 'Scroll-time cache-only fast path + file-stamp skipping + dual-lane scheduling',
    },
    steps: [
      {
        step: 1,
        nodeId: 'library-engine',
        title: { 'zh-Hant': '單次目錄列舉與 File Stamp 比對', en: 'Single-Pass Stamp Diff' },
        detail: {
          'zh-Hant': '以「檔案大小＋寫入時間」比對既有索引；未變動的卡片完全不開檔，大幅縮短冷啟動掃描。',
          en: 'Compares file size + LastWriteTime against index; unchanged PNGs are never opened on startup.',
        },
        artifact: { 'zh-Hant': '變更檔案清單（Delta）', en: 'Changed File Delta' },
      },
      {
        step: 2,
        nodeId: 'core-library',
        title: { 'zh-Hant': '純 Core 解析 PNG 與 Content Hash', en: 'Headless PNG & Content-Hash Parse' },
        detail: {
          'zh-Hant': '解析場景／角色／服裝卡片的 MessagePack 區段與 ZIPMOD 需求，並計算內容雜湊身分。',
          en: 'Extracts Scene/Character/Coordinate MessagePack metadata & ZIPMOD refs and computes payload hash.',
        },
        artifact: { 'zh-Hant': 'Card Metadata + ContentHash', en: 'Card Metadata + ContentHash' },
      },
      {
        step: 3,
        nodeId: 'thumbnail-pipeline',
        title: { 'zh-Hant': '捲動感知雙車道縮圖排程', en: 'Scroll-Aware Dual-Lane Scheduling' },
        detail: {
          'zh-Hant': '滑動中僅以 4 條輕量工作讀取現成快取；停手 140ms 後才升級為最多 2 並發的原圖解碼，並以可見車道優先。',
          en: 'Scroll runs 4 cache-only workers; 140ms settle unlocks 2-way decode with visible lane preempting prefetch.',
        },
        artifact: { 'zh-Hant': '已解碼縮圖快取', en: 'Decoded Thumbnail Bitmap' },
      },
      {
        step: 4,
        nodeId: 'winui-shell',
        title: { 'zh-Hant': '分批注入 UI 與就緒淡入', en: 'Batched Hydration & Ready Fade-In' },
        detail: {
          'zh-Hant': '首屏 200 張先上、其餘每批 1,000 張讓出 UI 執行緒；縮圖真正解碼完成才替換骨架。',
          en: 'Hydrates 200 cards immediately then 1,000/batch yielding UI; swaps skeleton only once decoded.',
        },
        artifact: { 'zh-Hant': '60fps 可操作圖片牆', en: 'Responsive Virtualized Wall' },
      },
    ],
  },
  {
    id: 'flow-import',
    code: 'FLOW 02',
    title: {
      'zh-Hant': '交易式批次匯入與來源反查',
      en: 'Transactional Batch Import & Metadata Resolution',
    },
    subtitle: {
      'zh-Hant': '拖放檢驗 → 內容去重 → 插件反查 → 整批原子提交／回滾',
      en: 'Drop inspect → Content dedup → Plugin lookup → Atomic commit / rollback',
    },
    steps: [
      {
        step: 1,
        nodeId: 'winui-shell',
        title: { 'zh-Hant': '拖放接收與匯入工作區', en: 'Drag-Drop Intake & Review Workspace' },
        detail: {
          'zh-Hant': '使用者一次丟入數十至數百張卡片，由 ImportReviewWorkspace 承接批次狀態。',
          en: 'Accepts batches of cards via drop or folder picker into ImportReviewWorkspace.',
        },
        artifact: { 'zh-Hant': 'ImportDropRequest', en: 'ImportDropRequest' },
      },
      {
        step: 2,
        nodeId: 'import-pipeline',
        title: { 'zh-Hant': '本機解析與內容雜湊去重', en: 'Local Inspection & Content-Hash Dedup' },
        detail: {
          'zh-Hant': 'ImportInspectionService 呼叫 Core 算出內容雜湊；同名同內容自動合併，不同內容才重命名。',
          en: 'ImportInspectionService computes payload hashes via Core; merges true duplicates, renames distinct collisions.',
        },
        artifact: { 'zh-Hant': '去重後待查清單', en: 'Deduplicated Candidates' },
      },
      {
        step: 3,
        nodeId: 'plugin-runtime',
        title: { 'zh-Hant': 'CapabilityRegistry 派發外部插件', en: 'Plugin Capability Dispatch' },
        detail: {
          'zh-Hant': '透過 IArtworkSource / IAuthorSource 查詢 Pixiv、Fanbox、Patreon 或 Bepis，補齊作者、分級與標籤。',
          en: 'Queries Pixiv, Fanbox, Patreon, or Bepis via IArtworkSource / IAuthorSource for author, rating & tags.',
        },
        artifact: { 'zh-Hant': '結構化來源元資料', en: 'Enriched Source Metadata' },
      },
      {
        step: 4,
        nodeId: 'external-plugins',
        title: { 'zh-Hant': '共享 Producer 抓取與本地快取', en: 'Shared Producer Fetch & Local Cache' },
        detail: {
          'zh-Hant': '插件以獨立 shutdown token 執行共享抓取與限流，並寫入插件專屬原子快取避免重複請求。',
          en: 'Plugins run deduplicated rate-limited fetches tied to runtime shutdown token with atomic disk caches.',
        },
        artifact: { 'zh-Hant': 'Author / Artwork / Tags', en: 'Author / Artwork / Tags' },
      },
      {
        step: 5,
        nodeId: 'infra-resilience',
        title: { 'zh-Hant': '整批交易提交與防抖落盤', en: 'Transactional Commit & Atomic Persistence' },
        detail: {
          'zh-Hant': '確認後由 ImportCommitService 一次搬移並原子寫入索引；任何 I/O 失敗整批回滾不留殘檔。',
          en: 'ImportCommitService moves files and commits metadata atomically; any failure rolls back the entire batch.',
        },
        artifact: { 'zh-Hant': '已入庫卡片與原子索引', en: 'Committed Cards & Index' },
      },
    ],
  },
  {
    id: 'flow-plugin-lifecycle',
    code: 'FLOW 03',
    title: {
      'zh-Hant': '插件隔離載入與共享 WebView2 生命週期',
      en: 'Plugin Isolation & Shared WebView2 Lifecycle',
    },
    subtitle: {
      'zh-Hant': 'Manifest 驗證 → 唯一型別邊界 → Profile Lease → 10 秒 Drain 關閉',
      en: 'Manifest check → Single type identity → Profile lease → 10s Drain shutdown',
    },
    steps: [
      {
        step: 1,
        nodeId: 'plugin-runtime',
        title: { 'zh-Hant': 'plugin.json 探索與版本閘門', en: 'plugin.json Discovery & Version Gate' },
        detail: {
          'zh-Hant': 'PluginCatalog 掃描插件目錄，比對 requires.sdk (2.x) 與 requires.core，不符則安全略過並提示更新。',
          en: 'PluginCatalog validates requires.sdk (2.x) and requires.core; incompatible plugins are cleanly rejected.',
        },
        artifact: { 'zh-Hant': '已驗證 Manifest 清單', en: 'Validated Plugin Manifests' },
      },
      {
        step: 2,
        nodeId: 'plugin-core',
        title: { 'zh-Hant': 'Default ALC 單一載入 SDK 與 Core', en: 'Default-ALC Single Load of SDK & Core' },
        detail: {
          'zh-Hant': '宿主先於預設 Context 載入 SDK 與 Core；隔離的 PluginLoadContext 對兩者回傳 null，防止型別分裂。',
          en: 'Host loads SDK & Core once in default ALC; isolated PluginLoadContexts defer to host to avoid type splits.',
        },
        artifact: { 'zh-Hant': '唯一執行期型別身分', en: 'Unified Runtime Type Identity' },
      },
      {
        step: 3,
        nodeId: 'external-plugins',
        title: { 'zh-Hant': '借用宿主 Profile 與 WebViewPage', en: 'Host Profile Lease & WebViewPage' },
        detail: {
          'zh-Hant': 'Pixiv／Fanbox 預設共享 pixiv-account lease，Patreon／Bepis 獨立；登入視窗與 cookies 不外洩至 log。',
          en: 'Pixiv/Fanbox share pixiv-account lease while Patreon/Bepis stay isolated; cookies never touch logs.',
        },
        artifact: { 'zh-Hant': 'Active Profile Lease', en: 'Active Profile Lease' },
      },
      {
        step: 4,
        nodeId: 'infra-resilience',
        title: { 'zh-Hant': '10 秒 DisposalDeadline 優雅關閉', en: '10s DisposalDeadline Graceful Drain' },
        detail: {
          'zh-Hant': '關窗時先關閉 admission、取消 shutdown token、等待進行中 producer 與排程收尾後才釋放磁碟與瀏覽器資源。',
          en: 'Closes admission, cancels shutdown token, drains active producers within 10s budget, then disposes stores.',
        },
        artifact: { 'zh-Hant': 'Clean Terminal State', en: 'Clean Terminal State' },
      },
    ],
  },
];
