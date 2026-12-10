import { Boxes, Cpu, ShieldCheck, Wrench } from 'lucide-react';
import type { ReactNode } from 'react';
import { useLocale } from '../../context/LocaleContext';
import { TECH_STACK_CATEGORIES } from '../../data/techStack';

const CATEGORY_ICONS: Record<string, ReactNode> = {
  'desktop-ui': <Boxes className="h-4 w-4 text-sky-600 dark:text-sky-400" />,
  'runtime-core': <Cpu className="h-4 w-4 text-emerald-600 dark:text-emerald-400" />,
  'plugin-platform': <Wrench className="h-4 w-4 text-amber-600 dark:text-amber-400" />,
  'quality-delivery': <ShieldCheck className="h-4 w-4 text-indigo-600 dark:text-indigo-400" />,
};

export function TechStackSection({ sectionCode = '03' }: { sectionCode?: string }) {
  const { locale, t } = useLocale();

  return (
    <section
      id="tech-stack"
      className="scroll-mt-20 border-b border-slate-200/80 py-16 sm:py-24 dark:border-slate-800/80"
    >
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        <div className="mb-10">
          <span className="font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
            {sectionCode} — Tech Stack
          </span>
          <h2 className="mt-2 text-2xl font-bold tracking-tight text-slate-950 sm:text-3xl dark:text-white">
            {locale === 'zh-Hant' ? '核心技術棧與工程工具' : 'Tech Stack & Engineering Tooling'}
          </h2>
          <p className="mt-2 max-w-2xl text-sm text-slate-600 dark:text-slate-400">
            {locale === 'zh-Hant'
              ? '以 .NET 10 與 WinUI 3 為基底，將核心解析與插件平台徹底分層，並透過自動化測試與 NetArchTest 守住架構邊界。'
              : 'Built on .NET 10 and WinUI 3 with strict layering across headless core parsing, isolated plugins, and automated architecture gates.'}
          </p>
        </div>

        <div className="grid gap-6 md:grid-cols-2">
          {TECH_STACK_CATEGORIES.map((category) => (
            <div
              key={category.id}
              className="rounded-2xl border border-slate-200 bg-white p-6 shadow-xs dark:border-slate-800 dark:bg-slate-900/60"
            >
              <div className="flex items-center gap-2.5">
                <span className="inline-flex h-8 w-8 items-center justify-center rounded-lg bg-slate-100 dark:bg-slate-800">
                  {CATEGORY_ICONS[category.id]}
                </span>
                <div>
                  <h3 className="text-base font-bold text-slate-950 dark:text-white">
                    {t(category.title)}
                  </h3>
                  <p className="text-xs text-slate-500 dark:text-slate-400">
                    {t(category.description)}
                  </p>
                </div>
              </div>

              <div className="mt-5 divide-y divide-slate-100 dark:divide-slate-800/80">
                {category.items.map((item) => (
                  <div key={item.name} className="py-3 first:pt-0 last:pb-0">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <span className="text-sm font-semibold text-slate-900 dark:text-slate-100">
                        {item.name}
                      </span>
                      {item.version && (
                        <span className="rounded-md bg-slate-100 px-2 py-0.5 font-mono text-[11px] font-medium text-slate-600 dark:bg-slate-800 dark:text-slate-300">
                          {item.version}
                        </span>
                      )}
                    </div>
                    <p className="mt-1 text-xs leading-relaxed text-slate-600 dark:text-slate-400">
                      {t(item.role)}
                    </p>
                  </div>
                ))}
              </div>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
