import type { LocalizedText } from '../types/site';

export interface RepoLink {
  id: string;
  label: LocalizedText;
  description: LocalizedText;
  path: string;
  href: string;
}

export const REPOSITORY_INFO = {
  owner: 'LowTechMaker',
  name: 'KoikatsuSceneGallery',
  version: 'v0.5.0',
  platform: 'Windows 10/11 · WinUI 3 · .NET 10',
  repoUrl: 'https://github.com/LowTechMaker/KoikatsuSceneGallery',
  releasesUrl: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/releases',
  issuesUrl: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/issues',
  headline: {
    'zh-Hant': '原始碼與最新版本',
    en: 'Source Code & Releases',
  } satisfies LocalizedText,
  summary: {
    'zh-Hant':
      '包含 WinUI 3 主程式、純 net10.0 核心庫、SDK 2.x／PluginCore 插件平台與 2,190+* 項自動化測試。',
    en:
      'Includes the WinUI 3 desktop host, pure net10.0 core library, SDK 2.x / PluginCore platform, and 2,190+* automated tests.',
  } satisfies LocalizedText,
  testCountFootnote: {
    'zh-Hant':
      '* 統計為主程式 xUnit 離線自動化測試（1,872 項純 .NET 單元測試 ＋ 322 項 Windows 整合測試，共 2,194 項）；不含 6 個獨立外掛各自測試，亦不代表人工 UI 驗收。',
    en:
      '* Offline xUnit tests in the main repo (1,872 pure .NET unit tests + 322 Windows integration tests = 2,194 total); excludes the 6 standalone plugin repos and does not represent manual UI acceptance.',
  } satisfies LocalizedText,
};

export const REPO_DOC_LINKS: RepoLink[] = [
  {
    id: 'project-overview',
    label: { 'zh-Hant': '專案總覽與設計動機', en: 'Project Overview' },
    description: {
      'zh-Hant': '三萬張卡片效能策略、核心取捨與誠實成果快照',
      en: '30k+ card performance strategy, core trade-offs, and honest outcomes',
    },
    path: 'docs/project-overview.md',
    href: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/blob/master/docs/project-overview.md',
  },
  {
    id: 'plugin-architecture',
    label: { 'zh-Hant': '插件平台架構與 ADR', en: 'Plugin Architecture & ADRs' },
    description: {
      'zh-Hant': 'ADR-001～005 演進、SDK 2.x、PluginCore 與 WebView2 Profile 隔離',
      en: 'ADR-001 to ADR-005, SDK 2.x, PluginCore, and WebView2 profile isolation',
    },
    path: 'docs/plugin-architecture.md',
    href: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/blob/master/docs/plugin-architecture.md',
  },
  {
    id: 'app-conventions',
    label: { 'zh-Hant': '主程式工程準則', en: 'App Engineering Conventions' },
    description: {
      'zh-Hant': 'DialogGate、原子寫入、優雅關閉與非同步事件安全規範',
      en: 'DialogGate, atomic file I/O, graceful shutdown, and async safety rules',
    },
    path: 'docs/app-conventions.md',
    href: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/blob/master/docs/app-conventions.md',
  },
  {
    id: 'acceptance',
    label: { 'zh-Hant': '驗收證據與待辦清單', en: 'Acceptance & Verification' },
    description: {
      'zh-Hant': '卡片相容性驗證結果與尚未完成的人工驗收項目',
      en: 'Card format parity evidence and remaining manual verification items',
    },
    path: 'ACCEPTANCE.md',
    href: 'https://github.com/LowTechMaker/KoikatsuSceneGallery/blob/master/ACCEPTANCE.md',
  },
];
