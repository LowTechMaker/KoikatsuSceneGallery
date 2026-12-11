/// <reference types="vite/client" />

import type { ChallengeSlot, FeatureSlot, LocalizedText } from '../types/site';
import galleryLight from '../assets/screenshots/gallery-light.webp';
import galleryDark from '../assets/screenshots/gallery-dark.webp';
import importLight from '../assets/screenshots/import-light.webp';
import importDark from '../assets/screenshots/import-dark.webp';
import launcherLight from '../assets/screenshots/launcher-light.webp';
import launcherDark from '../assets/screenshots/launcher-dark.webp';
import pluginsLight from '../assets/screenshots/plugins-light.webp';
import pluginsDark from '../assets/screenshots/plugins-dark.webp';

/**
 * Navigation labels shared across the site.
 */
export const NAV_ITEMS: { id: string; code: string; label: LocalizedText }[] = [
  { id: 'hero', code: '01', label: { 'zh-Hant': 'Overview', en: 'Overview' } },
  { id: 'features', code: '02', label: { 'zh-Hant': 'Features', en: 'Features' } },
  { id: 'architecture', code: '03', label: { 'zh-Hant': 'Architecture', en: 'Architecture' } },
  { id: 'flowchart', code: '04', label: { 'zh-Hant': 'Flowchart', en: 'Flowchart' } },
  { id: 'tech-stack', code: '05', label: { 'zh-Hant': 'Tech Stack', en: 'Tech Stack' } },
  { id: 'challenges', code: '06', label: { 'zh-Hant': 'Challenges', en: 'Challenges' } },
  { id: 'repository', code: '07', label: { 'zh-Hant': 'GitHub', en: 'GitHub' } },
];

export const FEATURE_SLOTS: FeatureSlot[] = [
  {
    id: 'feature-01',
    title: { 'zh-Hant': '場景圖庫', en: 'Scene gallery' },
    summary: {
      'zh-Hant': '從縮圖瀏覽本機收藏，快速找回想用的場景。',
      en: 'Browse your local collection by thumbnail.',
    },
    description: {
      'zh-Hant': '選定圖庫資料夾後，App 會掃描場景卡並建立縮圖。可用關鍵字、遊戲版本及分級縮小範圍，再開啟場景卡查看內容。',
      en: 'Choose a library folder to scan scene cards and build thumbnails. Narrow the gallery by keyword, game version, or rating, then open a card to view its details.',
    },
    screenshot: { light: galleryLight, dark: galleryDark },
    screenshotSize: { width: 1424, height: 745 },
    screenshotAlt: { 'zh-Hant': '圖庫的場景搜尋結果與進階篩選面板', en: 'Scene search results with the advanced filters open' },
    linkedNodeIds: ['winui-shell', 'library-engine', 'thumbnail-pipeline', 'core-library'],
    linkedFlowId: 'flow-scan-thumb',
  },
  {
    id: 'feature-02',
    title: { 'zh-Hant': '匯入與審核', en: 'Import and review' },
    summary: {
      'zh-Hant': '匯入前先確認來源、分級與儲存位置。',
      en: 'Review the source, rating, and destination before importing.',
    },
    description: {
      'zh-Hant': '加入本機檔案，或使用已安裝外掛支援的來源。分析完成後，可逐筆檢視與調整待匯入項目，再執行匯入。',
      en: 'Add local files or use a source supported by an installed plugin. After analysis, review and adjust individual items before importing.',
    },
    screenshot: { light: importLight, dark: importDark },
    screenshotSize: { width: 1424, height: 745 },
    screenshotAlt: { 'zh-Hant': '匯入頁面的檔案放置區與三步驟流程', en: 'The import file drop area and three-step workflow' },
    linkedNodeIds: ['winui-shell', 'import-pipeline', 'plugin-runtime', 'external-plugins'],
    linkedFlowId: 'flow-import',
  },
  {
    id: 'feature-03',
    title: { 'zh-Hant': '遊戲啟動器與模組', en: 'Game launcher and mods' },
    summary: {
      'zh-Hant': '從 App 開啟遊戲或 Studio，並查看場景需要的模組。',
      en: 'Open the game or Studio and inspect scene mod requirements.',
    },
    description: {
      'zh-Hant': '設定 Koikatsu 或 Koikatsu Sunshine 的安裝位置後，即可從啟動器開啟遊戲或 Studio。使用模組分析時，也能查看場景所需的 Zipmod。',
      en: 'Set the Koikatsu or Koikatsu Sunshine installation path to open the game or Studio from the launcher. Mod analysis can show which Zipmods a scene requires.',
    },
    screenshot: { light: launcherLight, dark: launcherDark },
    screenshotSize: { width: 1426, height: 746 },
    screenshotAlt: { 'zh-Hant': '實際啟動器畫面，含遊戲版本切換與 Studio、啟動遊戲按鈕', en: 'The launcher with the game version switcher, Studio and Start game buttons' },
    linkedNodeIds: ['mod-launcher', 'core-library', 'infra-resilience'],
  },
  {
    id: 'feature-04',
    title: { 'zh-Hant': '來源外掛', en: 'Source plugins' },
    summary: {
      'zh-Hant': '擴充可匯入的來源，並在設定中查看外掛狀態。',
      en: 'Extend the available import sources and check plugin status in Settings.',
    },
    description: {
      'zh-Hant': '來源外掛提供站點專用的分析與匯入能力。App 的外掛管理頁會列出已偵測到的外掛、版本和載入狀態。',
      en: 'Source plugins add site-specific analysis and import capabilities. The app’s plugin manager lists detected plugins, versions, and load status.',
    },
    screenshot: { light: pluginsLight, dark: pluginsDark },
    screenshotSize: { width: 1424, height: 745 },
    screenshotAlt: { 'zh-Hant': '已安裝外掛的名稱、版本與載入狀態', en: 'Installed plugins with versions and load status' },
    linkedNodeIds: ['plugin-runtime', 'plugin-core', 'external-plugins'],
    linkedFlowId: 'flow-plugin-lifecycle',
  },
];

/**
 * Placeholder slots for Section 05 (Engineering Challenges).
 */
export const CHALLENGE_SLOTS: ChallengeSlot[] = [
  { id: 'challenge-01', code: '01', slotKey: 'CHALLENGE_01' },
  { id: 'challenge-02', code: '02', slotKey: 'CHALLENGE_02' },
  { id: 'challenge-03', code: '03', slotKey: 'CHALLENGE_03' },
];
