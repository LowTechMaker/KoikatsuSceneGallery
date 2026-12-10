import { useState } from 'react';
import {
  ArrowRight,
  Compass,
  FolderKanban,
  Grid2x2,
  Layers,
  PackageCheck,
  Puzzle,
} from 'lucide-react';
import type { ReactNode } from 'react';
import { useLocale } from '../../context/LocaleContext';
import { ARCH_NODES } from '../../data/architecture';
import {
  FUNCTIONAL_DOMAINS,
  type FunctionalDomain,
} from '../../data/functionalArchitecture';

interface FunctionalArchitectureSectionProps {
  onExploreEngineering: (nodeId?: string) => void;
}

const DOMAIN_ICONS: Record<string, ReactNode> = {
  'domain-gallery': <Grid2x2 className="h-4 w-4" />,
  'domain-import': <FolderKanban className="h-4 w-4" />,
  'domain-discovery': <Compass className="h-4 w-4" />,
  'domain-mods': <PackageCheck className="h-4 w-4" />,
  'domain-plugins': <Puzzle className="h-4 w-4" />,
};

const ACCENT_STYLES: Record<
  FunctionalDomain['accent'],
  { icon: string; badge: string; active: string; dot: string }
> = {
  sky: {
    icon: 'bg-sky-500/10 text-sky-600 dark:bg-sky-400/15 dark:text-sky-400',
    badge: 'bg-sky-500/10 text-sky-700 dark:bg-sky-400/15 dark:text-sky-300',
    active: 'border-sky-500 ring-2 ring-sky-500/25 dark:border-sky-400',
    dot: 'bg-sky-500',
  },
  indigo: {
    icon: 'bg-indigo-500/10 text-indigo-600 dark:bg-indigo-400/15 dark:text-indigo-400',
    badge: 'bg-indigo-500/10 text-indigo-700 dark:bg-indigo-400/15 dark:text-indigo-300',
    active: 'border-indigo-500 ring-2 ring-indigo-500/25 dark:border-indigo-400',
    dot: 'bg-indigo-500',
  },
  emerald: {
    icon: 'bg-emerald-500/10 text-emerald-600 dark:bg-emerald-400/15 dark:text-emerald-400',
    badge: 'bg-emerald-500/10 text-emerald-700 dark:bg-emerald-400/15 dark:text-emerald-300',
    active: 'border-emerald-500 ring-2 ring-emerald-500/25 dark:border-emerald-400',
    dot: 'bg-emerald-500',
  },
  rose: {
    icon: 'bg-rose-500/10 text-rose-600 dark:bg-rose-400/15 dark:text-rose-400',
    badge: 'bg-rose-500/10 text-rose-700 dark:bg-rose-400/15 dark:text-rose-300',
    active: 'border-rose-500 ring-2 ring-rose-500/25 dark:border-rose-400',
    dot: 'bg-rose-500',
  },
  amber: {
    icon: 'bg-amber-500/10 text-amber-600 dark:bg-amber-400/15 dark:text-amber-400',
    badge: 'bg-amber-500/10 text-amber-700 dark:bg-amber-400/15 dark:text-amber-300',
    active: 'border-amber-500 ring-2 ring-amber-500/25 dark:border-amber-400',
    dot: 'bg-amber-500',
  },
};

export function FunctionalArchitectureSection({
  onExploreEngineering,
}: FunctionalArchitectureSectionProps) {
  const { locale, t } = useLocale();
  const [selectedDomainId, setSelectedDomainId] = useState<string>(FUNCTIONAL_DOMAINS[0].id);

  const selectedDomain =
    FUNCTIONAL_DOMAINS.find((d) => d.id === selectedDomainId) ?? FUNCTIONAL_DOMAINS[0];

  const linkedArchNodes = selectedDomain.linkedArchNodeIds
    .map((id) => ARCH_NODES.find((n) => n.id === id))
    .filter((n): n is NonNullable<typeof n> => Boolean(n));

  return (
    <section
      id="functional-map"
      className="scroll-mt-20 border-b border-slate-200/80 py-16 sm:py-24 dark:border-slate-800/80"
    >
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        {/* Header */}
        <div className="mb-10 flex flex-col gap-4 lg:flex-row lg:items-end lg:justify-between">
          <div>
            <span className="font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
              03 — Functional Architecture
            </span>
            <h2 className="mt-2 text-2xl font-bold tracking-tight text-slate-950 sm:text-3xl dark:text-white">
              {locale === 'zh-Hant' ? '產品功能架構圖' : 'Product Functional Architecture'}
            </h2>
            <p className="mt-2 max-w-2xl text-sm text-slate-600 dark:text-slate-400">
              {locale === 'zh-Hant'
                ? '以使用者視角一覽 KoikatsuSceneGallery 的五大能力模組；想看底層分層設計與流程圖，可隨時切換至「技術架構頁」。'
                : 'A user-centric map of KoikatsuSceneGallery’s five capability pillars. Jump to the Engineering page anytime for layered architecture and system flowcharts.'}
            </p>
          </div>

          <button
            type="button"
            onClick={() => onExploreEngineering(selectedDomain.linkedArchNodeIds[0])}
            className="inline-flex w-fit items-center gap-2 rounded-xl border border-sky-500/40 bg-sky-500/10 px-4 py-2.5 text-xs font-semibold text-sky-700 transition hover:bg-sky-500/20 dark:text-sky-300"
          >
            <Layers className="h-3.5 w-3.5" />
            <span>
              {locale === 'zh-Hant' ? '前往技術架構與流程圖頁' : 'Explore Technical Architecture'}
            </span>
            <ArrowRight className="h-3.5 w-3.5" />
          </button>
        </div>

        {/* Visual Functional Tree Canvas */}
        <div className="rounded-2xl border border-slate-200 bg-slate-100/60 p-5 sm:p-6 bg-dot-grid dark:border-slate-800 dark:bg-slate-900/40">
          {/* Root Node */}
          <div className="flex flex-col items-center">
            <div className="inline-flex items-center gap-2.5 rounded-xl border border-sky-500/50 bg-slate-900 px-5 py-2.5 text-white shadow-sm dark:bg-slate-100 dark:text-slate-950">
              <span className="h-2 w-2 rounded-full bg-sky-400 dark:bg-sky-600" />
              <span className="text-sm font-bold">KoikatsuSceneGallery</span>
              <span className="rounded bg-white/15 px-1.5 py-0.5 font-mono text-[10px] dark:bg-slate-900/10">
                5 {locale === 'zh-Hant' ? '大功能域' : 'Domains'}
              </span>
            </div>

            {/* Connector stem + horizontal distribution bar (desktop) */}
            <div className="hidden h-5 w-px bg-slate-300 lg:block dark:bg-slate-700" />
            <div className="hidden h-px w-[82%] bg-slate-300 lg:block dark:bg-slate-700" />
          </div>

          {/* 5 Functional Domain Pillars */}
          <div className="mt-5 grid gap-3.5 sm:grid-cols-2 lg:mt-0 lg:grid-cols-5">
            {FUNCTIONAL_DOMAINS.map((domain) => {
              const style = ACCENT_STYLES[domain.accent];
              const isSelected = domain.id === selectedDomain.id;

              return (
                <div key={domain.id} className="flex flex-col items-center">
                  {/* Vertical drop stem from distribution bar */}
                  <div className="hidden h-5 w-px bg-slate-300 lg:block dark:bg-slate-700" />

                  <button
                    type="button"
                    onClick={() => setSelectedDomainId(domain.id)}
                    className={`flex h-full w-full flex-col rounded-xl border bg-white p-4 text-left transition dark:bg-slate-950/90 ${
                      isSelected
                        ? style.active
                        : 'border-slate-200 hover:border-slate-300 dark:border-slate-800 dark:hover:border-slate-700'
                    }`}
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span
                        className={`inline-flex h-8 w-8 items-center justify-center rounded-lg ${style.icon}`}
                      >
                        {DOMAIN_ICONS[domain.id]}
                      </span>
                      <span
                        className={`rounded-md px-1.5 py-0.5 font-mono text-[10px] font-bold ${style.badge}`}
                      >
                        {domain.code}
                      </span>
                    </div>

                    <h3 className="mt-3 text-sm font-bold text-slate-950 dark:text-white">
                      {t(domain.title)}
                    </h3>
                    <p className="mt-1 text-[11px] leading-relaxed text-slate-500 dark:text-slate-400">
                      {t(domain.tagline)}
                    </p>

                    <ul className="mt-3.5 space-y-1.5 border-t border-slate-100 pt-3 dark:border-slate-800/80">
                      {domain.subFeatures.map((sub) => (
                        <li
                          key={sub.id}
                          className="flex items-center gap-1.5 text-[11.5px] text-slate-700 dark:text-slate-300"
                        >
                          <span className={`h-1.5 w-1.5 shrink-0 rounded-full ${style.dot}`} />
                          <span>{t(sub.label)}</span>
                        </li>
                      ))}
                    </ul>
                  </button>
                </div>
              );
            })}
          </div>

          {/* Selected Domain Detail & Engineering Bridge */}
          <div className="mt-5 grid gap-5 rounded-xl border border-slate-200 bg-white p-5 lg:grid-cols-12 lg:items-center dark:border-slate-800 dark:bg-slate-950">
            <div className="lg:col-span-7">
              <div className="flex items-center gap-2">
                <span
                  className={`rounded px-2 py-0.5 font-mono text-[10px] font-bold ${ACCENT_STYLES[selectedDomain.accent].badge}`}
                >
                  {selectedDomain.code}
                </span>
                <h4 className="text-sm font-bold text-slate-950 dark:text-white">
                  {t(selectedDomain.title)}
                </h4>
              </div>
              <p className="mt-2 text-xs leading-relaxed text-slate-600 dark:text-slate-300">
                {t(selectedDomain.userValue)}
              </p>
            </div>

            <div className="flex flex-col gap-3 border-t border-slate-200 pt-4 lg:col-span-5 lg:border-l lg:border-t-0 lg:pl-5 lg:pt-0 dark:border-slate-800">
              <div className="text-[11px] font-semibold uppercase tracking-wider text-slate-400 dark:text-slate-500">
                {locale === 'zh-Hant' ? '背後對應的系統模組' : 'Backed by Engineering Modules'}
              </div>
              <div className="flex flex-wrap gap-1.5">
                {linkedArchNodes.map((node) => (
                  <button
                    key={node.id}
                    type="button"
                    onClick={() => onExploreEngineering(node.id)}
                    className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-2.5 py-1 text-xs font-medium text-slate-700 transition hover:border-sky-400 hover:text-sky-700 dark:border-slate-800 dark:bg-slate-900 dark:text-slate-200 dark:hover:border-sky-500 dark:hover:text-sky-300"
                  >
                    <span>{t(node.title)}</span>
                    <ArrowRight className="h-3 w-3" />
                  </button>
                ))}
              </div>
            </div>
          </div>
        </div>
      </div>
    </section>
  );
}
