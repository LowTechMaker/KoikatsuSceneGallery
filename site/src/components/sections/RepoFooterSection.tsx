import {
  ArrowUp,
  ArrowUpRight,
  BookOpen,
  Bug,
  Download,
  Github,
} from 'lucide-react';
import { useLocale } from '../../context/LocaleContext';
import { REPOSITORY_INFO, REPO_DOC_LINKS } from '../../data/repository';
import type { SitePage } from '../Navbar';

interface RepoFooterSectionProps {
  sectionCode?: string;
  onNavigatePage?: (page: SitePage, sectionId?: string) => void;
}

export function RepoFooterSection({
  sectionCode = '04',
  onNavigatePage,
}: RepoFooterSectionProps) {
  const { locale, t } = useLocale();

  return (
    <footer id="repository" className="scroll-mt-20 py-16 sm:py-24">
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        <div className="mb-8">
          <span className="font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
            {sectionCode} — GitHub Repository
          </span>
        </div>

        {/* Main Repository CTA Card */}
        <div className="overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-xs dark:border-slate-800 dark:bg-slate-900/70">
          <div className="grid gap-8 p-6 sm:p-8 lg:grid-cols-12 lg:items-center">
            <div className="space-y-3 lg:col-span-7">
              <div className="flex flex-wrap items-center gap-2 font-mono text-xs">
                <span className="rounded-md bg-sky-500/10 px-2.5 py-1 font-semibold text-sky-700 dark:bg-sky-400/15 dark:text-sky-300">
                  {REPOSITORY_INFO.owner}/{REPOSITORY_INFO.name}
                </span>
                <span className="rounded-md bg-slate-100 px-2 py-1 text-slate-600 dark:bg-slate-800 dark:text-slate-300">
                  {REPOSITORY_INFO.version}
                </span>
                <span className="text-slate-400 dark:text-slate-500">
                  {REPOSITORY_INFO.platform}
                </span>
              </div>

              <h2 className="text-2xl font-bold tracking-tight text-slate-950 sm:text-3xl dark:text-white">
                {t(REPOSITORY_INFO.headline)}
              </h2>

              <p className="text-sm leading-relaxed text-slate-600 dark:text-slate-400">
                {t(REPOSITORY_INFO.summary)}
              </p>
            </div>

            <div className="flex flex-wrap gap-3 lg:col-span-5 lg:justify-end">
              <a
                href={REPOSITORY_INFO.repoUrl}
                target="_blank"
                rel="noopener noreferrer"
                className="inline-flex items-center gap-2 rounded-xl bg-slate-950 px-5 py-3 text-sm font-semibold text-white transition hover:bg-slate-800 dark:bg-white dark:text-slate-950 dark:hover:bg-slate-200"
              >
                <Github className="h-4 w-4" />
                <span>{locale === 'zh-Hant' ? '前往 GitHub 原始碼' : 'View on GitHub'}</span>
                <ArrowUpRight className="h-4 w-4" />
              </a>

              <a
                href={REPOSITORY_INFO.releasesUrl}
                target="_blank"
                rel="noopener noreferrer"
                className="inline-flex items-center gap-2 rounded-xl border border-slate-200 bg-white px-4 py-3 text-sm font-semibold text-slate-700 transition hover:border-slate-300 hover:bg-slate-50 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-200 dark:hover:border-slate-600 dark:hover:bg-slate-800"
              >
                <Download className="h-4 w-4" />
                <span>{locale === 'zh-Hant' ? '下載 Releases' : 'Releases'}</span>
              </a>

              <a
                href={REPOSITORY_INFO.issuesUrl}
                target="_blank"
                rel="noopener noreferrer"
                className="inline-flex items-center gap-2 rounded-xl border border-slate-200 bg-white px-4 py-3 text-sm font-semibold text-slate-700 transition hover:border-slate-300 hover:bg-slate-50 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-200 dark:hover:border-slate-600 dark:hover:bg-slate-800"
              >
                <Bug className="h-4 w-4" />
                <span>Issues</span>
              </a>
            </div>
          </div>

          {/* Engineering Documentation Links (shown only in zh-Hant since in-repo docs are written in Chinese) */}
          {locale === 'zh-Hant' && (
            <div className="border-t border-slate-200 bg-slate-50/70 p-6 sm:p-8 dark:border-slate-800 dark:bg-slate-950/50">
              <div className="mb-4 flex items-center gap-2 font-mono text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                <BookOpen className="h-3.5 w-3.5" />
                <span>專案內技術文件直達</span>
              </div>

              <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
                {REPO_DOC_LINKS.map((doc) => (
                  <a
                    key={doc.id}
                    href={doc.href}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="group flex flex-col justify-between rounded-xl border border-slate-200 bg-white p-4 transition hover:border-sky-400 hover:shadow-xs dark:border-slate-800 dark:bg-slate-900/70 dark:hover:border-sky-500/70"
                  >
                    <div>
                      <div className="flex items-start justify-between gap-2">
                        <span className="text-sm font-semibold text-slate-900 group-hover:text-sky-600 dark:text-slate-100 dark:group-hover:text-sky-400">
                          {t(doc.label)}
                        </span>
                        <ArrowUpRight className="h-3.5 w-3.5 shrink-0 text-slate-400 transition group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:text-sky-500" />
                      </div>
                      <p className="mt-1.5 text-xs leading-relaxed text-slate-600 dark:text-slate-400">
                        {t(doc.description)}
                      </p>
                    </div>
                    <code className="mt-3 block truncate font-mono text-[11px] text-slate-400 dark:text-slate-500">
                      {doc.path}
                    </code>
                  </a>
                ))}
              </div>
            </div>
          )}
        </div>

        {/* Bottom Footer Bar */}
        <div className="mt-10 flex flex-wrap items-center justify-between gap-4 border-t border-slate-200 pt-6 text-xs text-slate-500 dark:border-slate-800 dark:text-slate-400">
          <div className="flex flex-wrap items-center gap-x-3 gap-y-1 font-mono">
            <span className="font-semibold text-slate-700 dark:text-slate-200">
              {REPOSITORY_INFO.name}
            </span>
            <span>·</span>
            <span>{REPOSITORY_INFO.owner}</span>
            <span>·</span>
            <span>Built with Vite, React &amp; Tailwind CSS</span>
          </div>

          <div className="flex items-center gap-4">
            <button
              type="button"
              onClick={() => onNavigatePage?.('home')}
              className="cursor-pointer transition hover:text-slate-900 dark:hover:text-slate-100"
            >
              {locale === 'zh-Hant' ? '首頁' : 'Home'}
            </button>
            <button
              type="button"
              onClick={() => onNavigatePage?.('features')}
              className="cursor-pointer transition hover:text-slate-900 dark:hover:text-slate-100"
            >
              {locale === 'zh-Hant' ? 'App 功能' : 'Features'}
            </button>
            <button
              type="button"
              onClick={() => onNavigatePage?.('architecture')}
              className="cursor-pointer transition hover:text-slate-900 dark:hover:text-slate-100"
            >
              {locale === 'zh-Hant' ? '技術架構' : 'Engineering'}
            </button>
            <button
              type="button"
              onClick={() => window.scrollTo({ top: 0, behavior: 'smooth' })}
              className="inline-flex cursor-pointer items-center gap-1 font-medium text-slate-700 transition hover:text-sky-600 dark:text-slate-300 dark:hover:text-sky-400"
            >
              <ArrowUp className="h-3.5 w-3.5" />
              <span>{locale === 'zh-Hant' ? '回到頂部' : 'Top'}</span>
            </button>
          </div>
        </div>
      </div>
    </footer>
  );
}
