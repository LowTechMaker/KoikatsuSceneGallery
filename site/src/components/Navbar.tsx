import { Cpu, Github, Home, Languages, Monitor, Moon, Sun, Workflow } from 'lucide-react';
import { useLocale } from '../context/LocaleContext';
import { useTheme } from '../context/ThemeContext';
import type { LocalizedText } from '../types/site';

export type SitePage = 'home' | 'features' | 'architecture';

interface NavbarProps {
  currentPage: SitePage;
  onNavigatePage: (page: SitePage, sectionId?: string) => void;
}

const PAGE_SECTIONS: Record<
  SitePage,
  { id: string; code: string; label: LocalizedText }[]
> = {
  home: [
    { id: 'hero', code: '01', label: { 'zh-Hant': '概覽', en: 'Overview' } },
    { id: 'features', code: '02', label: { 'zh-Hant': '亮點', en: 'Highlights' } },
    { id: 'functional-map', code: '03', label: { 'zh-Hant': '功能架構', en: 'Functional Map' } },
  ],
  features: [
    { id: 'feature-flowchart', code: '01', label: { 'zh-Hant': '功能流程圖', en: 'Flowchart' } },
    { id: 'feature-showcase', code: '02', label: { 'zh-Hant': '畫面導覽', en: 'Screenshots' } },
  ],
  architecture: [
    { id: 'architecture', code: '01', label: { 'zh-Hant': '系統架構', en: 'Architecture' } },
    { id: 'flowchart', code: '02', label: { 'zh-Hant': '系統流程圖', en: 'Flowchart' } },
    { id: 'tech-stack', code: '03', label: { 'zh-Hant': '技術棧', en: 'Tech Stack' } },
    { id: 'challenges', code: '04', label: { 'zh-Hant': '工程挑戰', en: 'Challenges' } },
  ],
};

export function Navbar({ currentPage, onNavigatePage }: NavbarProps) {
  const { locale, toggleLocale, t } = useLocale();
  const { preference, resolvedTheme, toggleTheme, setPreference } = useTheme();
  const sectionLinks = PAGE_SECTIONS[currentPage];

  return (
    <header className="sticky top-0 z-40 border-b border-slate-200/80 bg-white/85 backdrop-blur-md dark:border-slate-800/80 dark:bg-slate-950/85">
      <div className="mx-auto flex h-16 max-w-6xl items-center justify-between gap-3 px-4 sm:px-6">
        {/* Brand + 3-Page Switcher */}
        <div className="flex items-center gap-2.5 sm:gap-3">
          <button
            type="button"
            onClick={() => onNavigatePage('home')}
            className="inline-flex items-center gap-2 rounded-lg px-2 py-1 text-left transition hover:bg-slate-100 dark:hover:bg-slate-900"
          >
            <span className="h-2 w-2 rounded-full bg-sky-500" />
            <span className="hidden font-mono text-xs font-bold tracking-tight text-slate-900 sm:inline dark:text-slate-100">
              KoikatsuSceneGallery
            </span>
          </button>

          <div
            role="tablist"
            aria-label={locale === 'zh-Hant' ? '頁面切換' : 'Page Switcher'}
            className="inline-flex shrink-0 items-center rounded-xl border border-slate-200 bg-slate-100 p-0.5 dark:border-slate-800 dark:bg-slate-900"
          >
            <a
              href="#/"
              role="tab"
              aria-selected={currentPage === 'home'}
              onClick={(e) => {
                e.preventDefault();
                onNavigatePage('home');
              }}
              className={`inline-flex shrink-0 cursor-pointer items-center gap-1.5 whitespace-nowrap rounded-lg px-2.5 py-1 text-xs font-semibold transition ${
                currentPage === 'home'
                  ? 'bg-white text-slate-950 shadow-xs dark:bg-slate-800 dark:text-white'
                  : 'text-slate-600 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-200'
              }`}
            >
              <Home className="h-3 w-3" />
              <span>{locale === 'zh-Hant' ? '首頁' : 'Home'}</span>
            </a>
            <a
              href="#/features"
              role="tab"
              aria-selected={currentPage === 'features'}
              onClick={(e) => {
                e.preventDefault();
                onNavigatePage('features');
              }}
              className={`inline-flex shrink-0 cursor-pointer items-center gap-1.5 whitespace-nowrap rounded-lg px-2.5 py-1 text-xs font-semibold transition ${
                currentPage === 'features'
                  ? 'bg-white text-slate-950 shadow-xs dark:bg-slate-800 dark:text-white'
                  : 'text-slate-600 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-200'
              }`}
            >
              <Workflow className="h-3 w-3" />
              <span>{locale === 'zh-Hant' ? 'App 功能' : 'Features'}</span>
            </a>
            <a
              href="#/architecture"
              role="tab"
              aria-selected={currentPage === 'architecture'}
              onClick={(e) => {
                e.preventDefault();
                onNavigatePage('architecture');
              }}
              className={`inline-flex shrink-0 cursor-pointer items-center gap-1.5 whitespace-nowrap rounded-lg px-2.5 py-1 text-xs font-semibold transition ${
                currentPage === 'architecture'
                  ? 'bg-white text-slate-950 shadow-xs dark:bg-slate-800 dark:text-white'
                  : 'text-slate-600 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-200'
              }`}
            >
              <Cpu className="h-3 w-3" />
              <span>{locale === 'zh-Hant' ? '技術架構' : 'Engineering'}</span>
            </a>
          </div>
        </div>

        {/* Context-Aware Section Anchors */}
        <nav aria-label="Section navigation" className="hidden items-center gap-1 xl:flex">
          {sectionLinks.map((item) => (
            <button
              key={item.id}
              type="button"
              onClick={() => onNavigatePage(currentPage, item.id)}
              className="rounded-lg px-2.5 py-1.5 text-xs font-medium text-slate-600 transition hover:bg-slate-100 hover:text-slate-950 dark:text-slate-400 dark:hover:bg-slate-900 dark:hover:text-slate-100"
            >
              <span className="mr-1 font-mono text-[10px] text-slate-400 dark:text-slate-500">
                {item.code}
              </span>
              {t(item.label)}
            </button>
          ))}
        </nav>

        {/* Right Controls: GitHub + Locale + Theme */}
        <div className="flex shrink-0 items-center gap-2">
          <button
            type="button"
            onClick={() => onNavigatePage(currentPage, 'repository')}
            aria-label={locale === 'zh-Hant' ? '跳轉到底部 GitHub 區塊' : 'Jump to GitHub section'}
            title={locale === 'zh-Hant' ? '跳轉到底部 GitHub 區塊' : 'Jump to GitHub section'}
            className="inline-flex cursor-pointer items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-xs font-semibold text-slate-700 transition hover:border-slate-300 hover:bg-slate-100 hover:text-slate-950 dark:border-slate-800 dark:bg-slate-900 dark:text-slate-200 dark:hover:border-slate-700 dark:hover:bg-slate-800 dark:hover:text-white"
          >
            <Github className="h-3.5 w-3.5" />
            <span className="hidden sm:inline">GitHub</span>
          </button>

          <button
            type="button"
            onClick={toggleLocale}
            title={locale === 'zh-Hant' ? 'Switch to English' : '切換為繁體中文'}
            className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-xs font-medium text-slate-700 transition hover:bg-slate-100 dark:border-slate-800 dark:bg-slate-900 dark:text-slate-200 dark:hover:bg-slate-800"
          >
            <Languages className="h-3.5 w-3.5" />
            <span>{locale === 'zh-Hant' ? '繁中' : 'EN'}</span>
          </button>

          <div className="inline-flex items-center rounded-lg border border-slate-200 bg-white p-0.5 dark:border-slate-800 dark:bg-slate-900">
            <button
              type="button"
              onClick={toggleTheme}
              aria-label="Toggle light or dark theme"
              title={resolvedTheme === 'dark' ? 'Switch to Light' : 'Switch to Dark'}
              className="inline-flex h-7 w-7 items-center justify-center rounded-md text-slate-700 transition hover:bg-slate-100 dark:text-slate-200 dark:hover:bg-slate-800"
            >
              {resolvedTheme === 'dark' ? (
                <Sun className="h-3.5 w-3.5" />
              ) : (
                <Moon className="h-3.5 w-3.5" />
              )}
            </button>
            {preference !== 'system' && (
              <button
                type="button"
                onClick={() => setPreference('system')}
                aria-label="Reset to system theme"
                title="Follow system theme"
                className="inline-flex h-7 w-7 items-center justify-center rounded-md text-slate-400 transition hover:bg-slate-100 hover:text-slate-700 dark:text-slate-500 dark:hover:bg-slate-800 dark:hover:text-slate-200"
              >
                <Monitor className="h-3.5 w-3.5" />
              </button>
            )}
          </div>
        </div>
      </div>
    </header>
  );
}
