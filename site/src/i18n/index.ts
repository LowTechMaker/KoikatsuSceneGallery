import type { Locale, LocalizedText } from '../types/site';

export const LOCALES: Locale[] = ['zh-Hant', 'en'];
export const DEFAULT_LOCALE: Locale = 'zh-Hant';

export const LOCALE_LABEL: Record<Locale, string> = {
  'zh-Hant': '繁體中文',
  en: 'English',
};

export type PageKey = 'home' | 'features' | 'architecture' | 'download' | 'changelog';

export const PAGE_SLUG: Record<PageKey, string> = {
  home: '',
  features: 'features/',
  architecture: 'architecture/',
  download: 'download/',
  changelog: 'changelog/',
};

export const PAGE_ORDER: PageKey[] = ['home', 'features', 'architecture', 'download', 'changelog'];

/** Site-root-relative URL honoring Astro's configured `base`. */
export function withBase(path: string): string {
  const base = import.meta.env.BASE_URL.replace(/\/$/, '');
  return `${base}/${path.replace(/^\//, '')}`;
}

export function pageUrl(lang: Locale, page: PageKey): string {
  return withBase(`${lang}/${PAGE_SLUG[page]}`);
}

export function isLocale(value: string | undefined): value is Locale {
  return value === 'zh-Hant' || value === 'en';
}

export function tx(text: LocalizedText, lang: Locale): string {
  return text[lang];
}

type Dict = Record<string, LocalizedText>;

/** All shared UI chrome strings. Page-specific copy lives in the page or in src/data. */
export const UI = {
  nav: {
    home: { 'zh-Hant': '首頁', en: 'Home' },
    features: { 'zh-Hant': '功能', en: 'Features' },
    architecture: { 'zh-Hant': '工程與架構', en: 'Engineering' },
    download: { 'zh-Hant': '下載', en: 'Download' },
    changelog: { 'zh-Hant': '更新日誌', en: 'Changelog' },
  },
  common: {
    skip: { 'zh-Hant': '跳到主要內容', en: 'Skip to content' },
    theme: { 'zh-Hant': '切換深淺色', en: 'Toggle theme' },
    language: { 'zh-Hant': '語言', en: 'Language' },
    github: { 'zh-Hant': '在 GitHub 查看', en: 'View on GitHub' },
    download: { 'zh-Hant': '下載最新版', en: 'Download latest' },
    allReleases: { 'zh-Hant': '所有版本', en: 'All releases' },
    issues: { 'zh-Hant': '回報問題', en: 'Report an issue' },
    docs: { 'zh-Hant': '延伸文件', en: 'Further reading' },
    footer: {
      'zh-Hant': '個人專案，與 Illusion／Koikatsu 官方無關。',
      en: 'An independent project. Not affiliated with Illusion or Koikatsu.',
    },
  },
} satisfies Record<string, Dict>;
