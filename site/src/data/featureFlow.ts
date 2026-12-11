import pluginsLight from '../assets/screenshots/plugins-light.webp';
import pluginsDark from '../assets/screenshots/plugins-dark.webp';
import importDropLight from '../assets/screenshots/import-light.webp';
import importDropDark from '../assets/screenshots/import-dark.webp';
import importReviewLight from '../assets/screenshots/flow/03-import-review-light.webp';
import importReviewDark from '../assets/screenshots/flow/03-import-review-dark.webp';
import galleryLight from '../assets/screenshots/gallery-light.webp';
import galleryDark from '../assets/screenshots/gallery-dark.webp';
import authorsTagsLight from '../assets/screenshots/flow/05-authors-tags-light.webp';
import authorsTagsDark from '../assets/screenshots/flow/05-authors-tags-dark.webp';
import discoveryLight from '../assets/screenshots/flow/06-discovery-light.webp';
import discoveryDark from '../assets/screenshots/flow/06-discovery-dark.webp';
import cardViewerLight from '../assets/screenshots/flow/07-card-viewer-light.webp';
import cardViewerDark from '../assets/screenshots/flow/07-card-viewer-dark.webp';
import launcherLight from '../assets/screenshots/launcher-light.webp';
import launcherDark from '../assets/screenshots/launcher-dark.webp';
import updatesLight from '../assets/screenshots/flow/09-analytics-mods-light.webp';
import updatesDark from '../assets/screenshots/flow/09-analytics-mods-dark.webp';
import type { LocalizedText } from '../types/site';

export interface DualThemeScreenshot {
  lightPath: string;
  darkPath: string;
  lightSrc?: ImageMetadata;
  darkSrc?: ImageMetadata;
  width: number;
  height: number;
  alt?: LocalizedText;
}

export interface FeatureFlowNode {
  id: string;
  stepCode: string;
  slotKey: string;
  stage: 'intake' | 'organize' | 'play';
  title: LocalizedText;
  shortTag: LocalizedText;
  overview: LocalizedText;
  actions: {
    'zh-Hant': string[];
    en: string[];
  };
  /** Linked engineering architecture node IDs on #/architecture */
  linkedArchNodeIds: string[];
  screenshot: DualThemeScreenshot;
}

/**
 * 9 user-facing workflow nodes for the dedicated App Features page (#/features).
 */
export const FEATURE_FLOW_NODES: FeatureFlowNode[] = [
  {
    id: 'flow-plugins',
    stepCode: '01',
    slotKey: 'FLOW_STEP_01_PLUGINS',
    stage: 'intake',
    title: { 'zh-Hant': '來源外掛與帳號設定', en: 'Source Plugins & Accounts' },
    shortTag: { 'zh-Hant': 'Pixiv / Fanbox / Patreon / Bepis', en: 'Pixiv / Fanbox / Patreon / Bepis' },
    overview: {
      'zh-Hant': '在設定頁管理已安裝的來源外掛、查看載入狀態與版本，並處理各網站的登入設定。',
      en: 'Manage installed source plugins in Settings, check their version and load status, and configure site sign-in.',
    },
    actions: {
      'zh-Hant': [
        '開啟外掛資料夾安裝或移除獨立插件（BepisDB、Pixiv、Fanbox、Patreon、MEGA Links 等）',
        '在個別外掛對話框內檢查 WebView2 帳號登入狀態或填入 API Key',
        '敏感設定與 Cookie 透過 Windows DPAPI 與獨立瀏覽器 Profile 儲存在本機',
      ],
      en: [
        'Open the plugins folder to add or remove standalone plugins (BepisDB, Pixiv, Fanbox, Patreon, MEGA Links)',
        'Check WebView2 sign-in status or configure API keys inside each plugin dialog',
        'Secrets and sessions stay local via Windows DPAPI and isolated browser profiles',
      ],
    },
    linkedArchNodeIds: ['plugin-runtime', 'plugin-core', 'external-plugins'],
    screenshot: {
      lightPath: 'src/assets/screenshots/plugins-light.webp',
      darkPath: 'src/assets/screenshots/plugins-dark.webp',
      lightSrc: pluginsLight,
      darkSrc: pluginsDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': '已安裝來源外掛的版本及載入狀態', en: 'Installed source plugins with versions and load status' },
    },
  },
  {
    id: 'flow-import-drop',
    stepCode: '02',
    slotKey: 'FLOW_STEP_02_IMPORT_DROP',
    stage: 'intake',
    title: { 'zh-Hant': '拖放匯入與分析', en: 'Drag-Drop Import & Scan' },
    shortTag: { 'zh-Hant': '去重與來源反查', en: 'Hash Dedup & Lookup' },
    overview: {
      'zh-Hant': '把下載或朋友傳來的 PNG 卡片、.zipmod 或壓縮檔直接拖進視窗，由程式自動解壓、解析與比對重複。',
      en: 'Drop PNG cards, .zipmod files, or zip archives into the window to unpack, inspect, and check for duplicates automatically.',
    },
    actions: {
      'zh-Hant': [
        '自動解開 .zip 壓縮檔並辨識場景、角色、服裝卡與 Mod 檔案',
        '依卡片實際內容雜湊比對重複，避免檔名不同但內容相同的重複入庫',
        '可開啟「已辨識貼文直接匯入」，省去重複確認已知來源的步驟',
      ],
      en: [
        'Automatically unpacks .zip archives and classifies Scene, Character, Coordinate cards, and mods',
        'Checks duplicates by card payload hash rather than filename',
        'Optional toggle to import already-recognized posts right away without manual review',
      ],
    },
    linkedArchNodeIds: ['import-pipeline', 'core-library'],
    screenshot: {
      lightPath: 'src/assets/screenshots/import-light.webp',
      darkPath: 'src/assets/screenshots/import-dark.webp',
      lightSrc: importDropLight,
      darkSrc: importDropDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': '拖放檔案區與三階段匯入流程', en: 'File drop area and three-stage import workflow' },
    },
  },
  {
    id: 'flow-import-review',
    stepCode: '03',
    slotKey: 'FLOW_STEP_03_IMPORT_REVIEW',
    stage: 'intake',
    title: { 'zh-Hant': '批次審核與確認入庫', en: 'Batch Review & Commit' },
    shortTag: { 'zh-Hant': '調整作者、分級與衝突', en: 'Author, Rating & Conflicts' },
    overview: {
      'zh-Hant': '分析完成後進入審核清單，可一次勾選多張未辨識卡片補填來源網址、指定作者或調整分級，再整批寫入圖庫。',
      en: 'Review analyzed items in a batch list: attach a post URL, assign an author, or adjust ratings before committing them to your library.',
    },
    actions: {
      'zh-Hant': [
        '勾選多筆未辨識卡片，直接貼上貼文網址、作品 ID 或以圖搜圖補齊來源',
        '調整每張卡片的 G / R-18 / R-18G 分級與目標存放位置',
        '確認後以整批交易方式搬移檔案，中途失敗自動回滾不留殘檔',
      ],
      en: [
        'Select unidentified cards in bulk to paste a post URL, artwork ID, or run reverse image search',
        'Adjust G / R-18 / R-18G ratings and destination paths before saving',
        'Commits the batch transactionally so partial failures roll back cleanly',
      ],
    },
    linkedArchNodeIds: ['mvvm-viewmodels', 'import-pipeline', 'infra-resilience'],
    screenshot: {
      lightPath: 'src/assets/screenshots/flow/03-import-review-light.webp',
      darkPath: 'src/assets/screenshots/flow/03-import-review-dark.webp',
      lightSrc: importReviewLight,
      darkSrc: importReviewDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': '待審核的角色與服裝卡片及分級', en: 'Character and outfit cards awaiting review, with their ratings' },
    },
  },
  {
    id: 'flow-gallery',
    stepCode: '04',
    slotKey: 'FLOW_STEP_04_GALLERY',
    stage: 'organize',
    title: { 'zh-Hant': '圖庫檢索與進階篩選', en: 'Gallery & Advanced Filters' },
    shortTag: { 'zh-Hant': '場景／角色／服裝牆', en: 'Scene / Chara / Coord Wall' },
    overview: {
      'zh-Hant': '在同一頁面切換場景、角色與服裝圖庫，搭配關鍵字搜尋、分級開關與進階篩選面板快速縮小範圍。',
      en: 'Switch between Scenes, Characters, and Coordinates in one view, narrowing results with keyword search, rating toggles, and advanced filters.',
    },
    actions: {
      'zh-Hant': [
        '用頂部 G / R-18 / R-18G 開關即時切換顯示的分級範圍',
        '打開右側 Filters 面板依遊戲版本、解析度規則或無來源狀態篩選',
        '依修改時間、名稱等條件排序，並將同組多版本卡片摺疊顯示',
      ],
      en: [
        'Toggle G / R-18 / R-18G visibility from the top bar at any time',
        'Filter by game environment, image resolution rules, or missing-source status in the Filters flyout',
        'Sort by date or name and collapse multi-variant card groups neatly',
      ],
    },
    linkedArchNodeIds: ['winui-shell', 'library-engine', 'thumbnail-pipeline'],
    screenshot: {
      lightPath: 'src/assets/screenshots/gallery-light.webp',
      darkPath: 'src/assets/screenshots/gallery-dark.webp',
      lightSrc: galleryLight,
      darkSrc: galleryDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': '室內場景的縮圖牆與進階篩選', en: 'Interior scene thumbnails and advanced filters' },
    },
  },
  {
    id: 'flow-authors-tags',
    stepCode: '05',
    slotKey: 'FLOW_STEP_05_AUTHORS_TAGS',
    stage: 'organize',
    title: { 'zh-Hant': '作者頁與標籤雲', en: 'Authors & Tag Cloud' },
    shortTag: { 'zh-Hant': '依作者、標籤與貼文追卡', en: 'Browse by Author, Tag & Post' },
    overview: {
      'zh-Hant': '不靠資料夾結構，改用作者與標籤脈絡瀏覽本機收藏，方便回頭翻找同一位作者的所有作品。',
      en: 'Browse your local library by author or tag instead of folder paths, making it easy to view everything from one creator.',
    },
    actions: {
      'zh-Hant': [
        '依來源分頁（Pixiv、BepisDB、Fanbox、Patreon 等）列出作者與各類卡片數量',
        '點進作者頁查看該作者的場景、角色與服裝清單，或依貼文分組檢視',
        '在標籤頁搜尋中／日／英文標籤，直接列出對應卡片',
      ],
      en: [
        'Lists authors grouped by source (Pixiv, BepisDB, Fanbox, Patreon) with card counts per type',
        'Open an author page to browse all their scenes, characters, outfits, and linked posts',
        'Search bilingual tags in the Tag Cloud to jump straight to matching cards',
      ],
    },
    linkedArchNodeIds: ['library-engine', 'plugin-runtime'],
    screenshot: {
      lightPath: 'src/assets/screenshots/flow/05-authors-tags-light.webp',
      darkPath: 'src/assets/screenshots/flow/05-authors-tags-dark.webp',
      lightSrc: authorsTagsLight,
      darkSrc: authorsTagsDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': 'BepisDB 的作者卡片，顯示名稱、頭像與場景、角色及服裝卡片數量', en: 'BepisDB author cards with names, avatars, and counts of scene, character, and outfit cards' },
    },
  },
  {
    id: 'flow-discovery',
    stepCode: '06',
    slotKey: 'FLOW_STEP_06_DISCOVERY',
    stage: 'organize',
    title: { 'zh-Hant': '探索、評分與書架', en: 'Discovery, Rating & Shelf' },
    shortTag: { 'zh-Hant': '今天玩什麼／隨機探索／書架', en: 'Home / Random / Custom Shelves' },
    overview: {
      'zh-Hant': '收藏多了容易只開固定幾張，隨機探索會把符合條件的卡片洗牌發成一手牌，方便隨手翻找並標記想玩的卡片。',
      en: 'Deals matching cards onto a rack as a shuffled hand so you can flip through older cards, mark favorites, or build custom shelves.',
    },
    actions: {
      'zh-Hant': [
        '支援先輸入關鍵字或篩選條件，再針對該範圍洗牌發牌（Deal next hand）',
        '游標移過卡片即可預覽，點擊直接開啟大圖與詳情',
        '搭配分級評價頁與推薦頁，把想試或喜歡的卡片加入清單',
      ],
      en: [
        'Filter or search first, then shuffle and deal hands from that subset (Deal next hand)',
        'Hover a card on the rack to peek, or click to inspect full details',
        'Pair with Rating and Recommended views to queue or favorite cards',
      ],
    },
    linkedArchNodeIds: ['winui-shell', 'library-engine'],
    screenshot: {
      lightPath: 'src/assets/screenshots/flow/06-discovery-light.webp',
      darkPath: 'src/assets/screenshots/flow/06-discovery-dark.webp',
      lightSrc: discoveryLight,
      darkSrc: discoveryDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': '隨機探索抽出的 G 級室內場景', en: 'A hand of general-audience interior scenes in Random Discovery' },
    },
  },
  {
    id: 'flow-card-viewer',
    stepCode: '07',
    slotKey: 'FLOW_STEP_07_CARD_VIEWER',
    stage: 'play',
    title: { 'zh-Hant': '卡片詳情與缺 Mod 檢查', en: 'Card Viewer & Mod Check' },
    shortTag: { 'zh-Hant': '開遊戲前先確認 ZIPMOD', en: 'ZIPMOD Check Before Launch' },
    overview: {
      'zh-Hant': '點開卡片可放大檢視原圖、用下方膠捲列切換前後卡片，並在右側詳情欄查看檔案資訊與 Mod 相依檢查結果。',
      en: 'Inspect the full card image, step through neighbors on the bottom filmstrip, and check metadata and ZIPMOD dependencies in the side pane.',
    },
    actions: {
      'zh-Hant': [
        '直接比對卡片內嵌的 ZIPMOD 清單與本機遊戲資料夾，開遊戲前就知道缺幾個 Mod',
        '顯示作者、貼文來源、解析度、檔案大小、實際路徑與複製／開啟資料夾動作',
        '支援鍵盤快速切換卡片、縮放圖片、標記喜歡／待玩與調整分級',
      ],
      en: [
        'Compares embedded ZIPMOD requirements against your local game folder before launching',
        'Shows author, source link, resolution, file size, file path, and quick file actions',
        'Supports keyboard navigation, zoom controls, flags, and rating edits in place',
      ],
    },
    linkedArchNodeIds: ['core-library', 'mod-launcher'],
    screenshot: {
      lightPath: 'src/assets/screenshots/flow/07-card-viewer-light.webp',
      darkPath: 'src/assets/screenshots/flow/07-card-viewer-dark.webp',
      lightSrc: cardViewerLight,
      darkSrc: cardViewerDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': '場景大圖、下方縮圖列及展開的右側詳情，顯示作者、卡片資訊與 Mod 相依檢查結果', en: 'An enlarged scene, thumbnail strip, and open details pane showing the author, card information, and mod dependency check' },
    },
  },
  {
    id: 'flow-launcher',
    stepCode: '08',
    slotKey: 'FLOW_STEP_08_LAUNCHER',
    stage: 'play',
    title: { 'zh-Hant': '遊戲與 Studio 啟動器', en: 'Game & Studio Launcher' },
    shortTag: { 'zh-Hant': '啟動對應版本與工具', en: 'Launch Builds & Tools' },
    overview: {
      'zh-Hant': '在設定裡指定 Koikatsu 或 Koikatsu Sunshine 的安裝目錄後，就能直接從啟動器切換遊戲版本並開啟遊戲或 Studio。',
      en: 'Point Settings to your Koikatsu or Koikatsu Sunshine folders to switch builds and launch the game or Studio directly.',
    },
    actions: {
      'zh-Hant': [
        '於單一畫面切換 Koikatsu 與 Koikatsu Sunshine 安裝實例',
        '提供 Studio 與 Start game 快速啟動鈕，以及遊戲設定與健康檢查選單',
        '可設定啟動遊戲時自動最小化視窗，結束後自動恢復並記錄本次遊玩時間',
      ],
      en: [
        'Switch between Koikatsu and Koikatsu Sunshine installations from one screen',
        'Direct Studio and Start game buttons plus a menu for game settings and health checks',
        'Optional minimize-while-running behavior with automatic session tracking on exit',
      ],
    },
    linkedArchNodeIds: ['mod-launcher', 'winui-shell'],
    screenshot: {
      lightPath: 'src/assets/screenshots/launcher-light.webp',
      darkPath: 'src/assets/screenshots/launcher-dark.webp',
      lightSrc: launcherLight,
      darkSrc: launcherDark,
      width: 1426,
      height: 746,
      alt: { 'zh-Hant': '實際啟動器畫面，含遊戲版本切換與 Studio、啟動遊戲按鈕', en: 'The launcher with the game version switcher, Studio and Start game buttons' },
    },
  },
  {
    id: 'flow-analytics-mods',
    stepCode: '09',
    slotKey: 'FLOW_STEP_09_ANALYTICS_MODS',
    stage: 'play',
    title: { 'zh-Hant': '遊玩統計與 Mod 更新', en: 'Usage Analytics & Mod Updates' },
    shortTag: { 'zh-Hant': '歷史紀錄、統計與更新追蹤', en: 'History, Stats & Mod Updates' },
    overview: {
      'zh-Hant': '集中檢查本機遊戲資料夾的 BepInEx 外掛與 Zipmod 是否有新版本，並搭配使用紀錄與統計頁掌握常用卡片與外掛狀態。',
      en: 'Checks BepInEx plugins and zipmods in your game folders for newer releases, alongside usage history and analytics views.',
    },
    actions: {
      'zh-Hant': [
        '列出本機已安裝版本與遠端最新版本差異，支援單筆下載安裝或一次全部更新',
        '可依名稱、Repo 或檔名過濾更新清單，也能忽略不想更新的項目',
        '搭配左側 Usage log 與 Analytics 檢視遊玩時間與常開卡片紀錄',
      ],
      en: [
        'Shows installed vs. latest versions with single-item download or Update all',
        'Filter updates by name, repo, or filename, and ignore items you want to pin',
        'Pair with Usage log and Analytics to review play sessions and card history',
      ],
    },
    linkedArchNodeIds: ['library-engine', 'mod-launcher'],
    screenshot: {
      lightPath: 'src/assets/screenshots/flow/09-analytics-mods-light.webp',
      darkPath: 'src/assets/screenshots/flow/09-analytics-mods-dark.webp',
      lightSrc: updatesLight,
      darkSrc: updatesDark,
      width: 1424,
      height: 745,
      alt: { 'zh-Hant': '外掛與模組的可用更新清單', en: 'Available plugin and mod updates' },
    },
  },
];
