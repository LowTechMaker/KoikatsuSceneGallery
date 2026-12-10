import type { LocalizedText } from '../types/site';

export interface FunctionalSubFeature {
  id: string;
  label: LocalizedText;
}

export interface FunctionalDomain {
  id: string;
  code: string;
  accent: 'sky' | 'indigo' | 'emerald' | 'amber' | 'rose';
  title: LocalizedText;
  tagline: LocalizedText;
  userValue: LocalizedText;
  subFeatures: FunctionalSubFeature[];
  /** Corresponding architecture node IDs on the Engineering page */
  linkedArchNodeIds: string[];
}

export const FUNCTIONAL_DOMAINS: FunctionalDomain[] = [
  {
    id: 'domain-gallery',
    code: 'F1',
    accent: 'sky',
    title: { 'zh-Hant': '三萬張卡也很流暢', en: '30k+ Gallery' },
    tagline: {
      'zh-Hant': '三萬張卡也很流暢（相較於直接硬上解碼，不做可見與不可見圖片的區分）',
      en: 'Inspect cards outside the game with smooth scrolling',
    },
    userValue: {
      'zh-Hant':
        '自動辨識場景、角色與服裝卡，用檔案時間戳跳過未變動檔案；搭配作者、標籤、分級、群組與自訂書架，找卡不再靠記憶力與資料夾路徑。',
      en: 'Detects Scene, Character, and Coordinate cards while skipping unchanged files on startup. Filter by author, tag, rating, group, or shelf without moving files.',
    },
    subFeatures: [
      { id: 'f1-1', label: { 'zh-Hant': '場景／角色／服裝圖庫', en: 'Scene / Chara / Coord Views' } },
      { id: 'f1-2', label: { 'zh-Hant': '多條件篩選與分組', en: 'Multi-Facet Filter & Grouping' } },
      { id: 'f1-3', label: { 'zh-Hant': '作者頁與雙語標籤雲', en: 'Author Pages & Tag Cloud' } },
      { id: 'f1-4', label: { 'zh-Hant': '評分、最愛與書架', en: 'Ratings, Favorites & Shelves' } },
    ],
    linkedArchNodeIds: ['winui-shell', 'library-engine', 'thumbnail-pipeline', 'core-library'],
  },
  {
    id: 'domain-import',
    code: 'F2',
    accent: 'indigo',
    title: { 'zh-Hant': '交易式匯入與去重', en: 'Transactional Import' },
    tagline: {
      'zh-Hant': '拖放自動辨識、內容雜湊去重、整批確認入庫',
      en: 'Drop-in analysis, payload-hash dedup & batch review',
    },
    userValue: {
      'zh-Hant':
        '以卡片內容雜湊判斷重複（改名或重壓縮預覽圖仍能認出）；整批待審核項目可一次調整作者、分級與目的路徑，失敗自動整批回滾不留半成品。',
      en: 'Deduplicates by card payload hash regardless of filename or preview re-encoding. Review and adjust batches before committing atomically with full rollback.',
    },
    subFeatures: [
      { id: 'f2-1', label: { 'zh-Hant': '拖放與資料夾批次匯入', en: 'Drag-Drop Batch Intake' } },
      { id: 'f2-2', label: { 'zh-Hant': '內容雜湊自動去重', en: 'Content-Hash Deduplication' } },
      { id: 'f2-3', label: { 'zh-Hant': '批次審核與衝突處理', en: 'Batch Review & Conflict UI' } },
      { id: 'f2-4', label: { 'zh-Hant': '交易式搬檔與失敗回滾', en: 'Atomic Commit & Rollback' } },
    ],
    linkedArchNodeIds: ['import-pipeline', 'mvvm-viewmodels', 'infra-resilience'],
  },
  {
    id: 'domain-discovery',
    code: 'F3',
    accent: 'emerald',
    title: { 'zh-Hant': '探索與遊戲啟動器', en: 'Discovery & Launcher' },
    tagline: {
      'zh-Hant': '根據已有卡片的外掛資料和使用分析隨機推薦，並內附一個簡單的多版本啟動器。',
      en: 'Jump from discovery lists straight into Game or Studio',
    },
    userValue: {
      'zh-Hant':
        '首頁整合「今天玩什麼」、隨機探索、想試的清單與近期遊玩紀錄，不再永遠只開熟悉的那幾張；挑中場景後直接一鍵啟動對應遊戲版本。',
      en: 'Surfaces daily picks, random discovery, wishlists, and play history so your collection stays fresh. Launch the matching game or Studio build in one click.',
    },
    subFeatures: [
      { id: 'f3-1', label: { 'zh-Hant': '首頁與隨機探索', en: 'Home & Random Discovery' } },
      { id: 'f3-2', label: { 'zh-Hant': '遊玩歷史與使用統計', en: 'Play History & Analytics' } },
      { id: 'f3-3', label: { 'zh-Hant': '多版本遊戲／Studio 啟動', en: 'Game & Studio Launcher' } },
      { id: 'f3-4', label: { 'zh-Hant': '遊戲內選卡器協作', en: 'In-Game Picker Companion' } },
    ],
    linkedArchNodeIds: ['mod-launcher', 'winui-shell', 'library-engine'],
  },
  {
    id: 'domain-mods',
    code: 'F4',
    accent: 'rose',
    title: { 'zh-Hant': 'Mod 相依與更新檢查', en: 'Mod Check & Updates' },
    tagline: {
      'zh-Hant': '開遊戲前先知道缺幾個 ZIPMOD，驗證前不誤報',
      en: 'Know missing ZIPMODs before launching—never false-alarm',
    },
    userValue: {
      'zh-Hant':
        '直接讀取卡片內嵌的 ZIPMOD 相依清單並比對本機已安裝模組；掃描完成前明確顯示「檢查中」，確保開遊戲前資訊準確可靠。',
      en: 'Cross-references embedded card ZIPMOD lists against local installs, showing "checking" until verified so you never get misleading missing-mod warnings.',
    },
    subFeatures: [
      { id: 'f4-1', label: { 'zh-Hant': '卡片 ZIPMOD 需求解析', en: 'Card ZIPMOD Parsing' } },
      { id: 'f4-2', label: { 'zh-Hant': '本機模組缺件即時比對', en: 'Local Missing-Mod Diff' } },
      { id: 'f4-3', label: { 'zh-Hant': 'Mod 更新清單檢視', en: 'Mod Updates Tracking' } },
      { id: 'f4-4', label: { 'zh-Hant': '卡片檢視器詳細資訊', en: 'Card Inspector Details' } },
    ],
    linkedArchNodeIds: ['mod-launcher', 'core-library'],
  },
  {
    id: 'domain-plugins',
    code: 'F5',
    accent: 'amber',
    title: { 'zh-Hant': '來源外掛與帳號管理', en: 'Source Plugins & Accounts' },
    tagline: {
      'zh-Hant': '外部來源獨立擴充，統一登入與密鑰保護',
      en: 'Isolated source plugins with unified profiles & DPAPI',
    },
    userValue: {
      'zh-Hant':
        'Pixiv、Fanbox、Patreon、BepisDB、MegaLinks 與更新通知皆為獨立插件；宿主統一管理 WebView2 登入狀態（支援共用或隔離）與本機 DPAPI 加密密鑰。',
      en: 'Pixiv, Fanbox, Patreon, BepisDB, MegaLinks, and update checks run as independent plugins with host-managed WebView2 sign-in profiles and DPAPI secrets.',
    },
    subFeatures: [
      { id: 'f5-1', label: { 'zh-Hant': 'Pixiv / Fanbox / Patreon', en: 'Pixiv / Fanbox / Patreon' } },
      { id: 'f5-2', label: { 'zh-Hant': 'BepisDB / MegaLinks', en: 'BepisDB / MegaLinks' } },
      { id: 'f5-3', label: { 'zh-Hant': 'WebView2 登入狀態管理', en: 'WebView2 Profile & Status' } },
      { id: 'f5-4', label: { 'zh-Hant': 'GitHub 版本更新通知', en: 'GitHub Release Updates' } },
    ],
    linkedArchNodeIds: ['plugin-runtime', 'plugin-core', 'external-plugins'],
  },
];
