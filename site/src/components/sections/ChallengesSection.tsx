import { AlertTriangle, ArrowUpRight, CheckCircle2, Cpu, FileText } from 'lucide-react';
import { useLocale } from '../../context/LocaleContext';
import { THIRTY_K_CHALLENGE } from '../../data/overview';

export function ChallengesSection({ sectionCode = '04' }: { sectionCode?: string }) {
  const { locale, t } = useLocale();

  return (
    <section
      id="challenges"
      className="scroll-mt-20 border-b border-slate-200/80 py-16 sm:py-24 dark:border-slate-800/80"
    >
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        <div className="mb-10">
          <span className="font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
            {sectionCode} — Engineering Challenge
          </span>
          <h2 className="mt-2 text-2xl font-bold tracking-tight text-slate-950 sm:text-3xl dark:text-white">
            {t(THIRTY_K_CHALLENGE.title)}
          </h2>
          <p className="mt-2 max-w-3xl text-sm leading-relaxed text-slate-600 dark:text-slate-400">
            {t(THIRTY_K_CHALLENGE.subtitle)}
          </p>
        </div>

        {/* Focused 30k+ Scale Case Study Card */}
        <div className="overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-xs dark:border-slate-800 dark:bg-slate-900/60">
          {/* Top Metrics Strip */}
          <div className="grid grid-cols-2 divide-x divide-y divide-slate-200 border-b border-slate-200 bg-slate-50/80 sm:grid-cols-4 sm:divide-y-0 dark:divide-slate-800 dark:border-slate-800 dark:bg-slate-950/50">
            {THIRTY_K_CHALLENGE.metrics.map((metric) => (
              <div key={metric.value} className="p-4 sm:p-5">
                <div className="font-mono text-xl font-extrabold tracking-tight text-sky-600 sm:text-2xl dark:text-sky-400">
                  {metric.value}
                </div>
                <div className="mt-1 text-xs text-slate-500 dark:text-slate-400">
                  {t(metric.label)}
                </div>
              </div>
            ))}
          </div>

          {/* 3-Column Breakdown: Problem -> Core Method -> Verified Result */}
          <div className="grid gap-6 p-6 sm:p-8 lg:grid-cols-3">
            {/* Problem */}
            <div className="space-y-3">
              <div className="flex items-center gap-2 text-amber-600 dark:text-amber-400">
                <AlertTriangle className="h-4 w-4 shrink-0" />
                <h3 className="text-sm font-bold uppercase tracking-wide">
                  {t(THIRTY_K_CHALLENGE.problem.title)}
                </h3>
              </div>
              <ul className="space-y-2.5 text-sm leading-relaxed text-slate-600 dark:text-slate-300">
                {THIRTY_K_CHALLENGE.problem.points[locale].map((point, idx) => (
                  <li key={idx} className="flex gap-2">
                    <span className="mt-2 h-1.5 w-1.5 shrink-0 rounded-full bg-amber-500" />
                    <span>{point}</span>
                  </li>
                ))}
              </ul>
            </div>

            {/* Solution / Core Method */}
            <div className="space-y-3 border-t border-slate-200 pt-6 lg:border-l lg:border-t-0 lg:pl-6 lg:pt-0 dark:border-slate-800">
              <div className="flex items-center gap-2 text-sky-600 dark:text-sky-400">
                <Cpu className="h-4 w-4 shrink-0" />
                <h3 className="text-sm font-bold uppercase tracking-wide">
                  {t(THIRTY_K_CHALLENGE.solution.title)}
                </h3>
              </div>
              <ul className="space-y-2.5 text-sm leading-relaxed text-slate-600 dark:text-slate-300">
                {THIRTY_K_CHALLENGE.solution.points[locale].map((point, idx) => (
                  <li key={idx} className="flex gap-2">
                    <span className="mt-2 h-1.5 w-1.5 shrink-0 rounded-full bg-sky-500" />
                    <span>{point}</span>
                  </li>
                ))}
              </ul>
            </div>

            {/* Verified Result & Docs */}
            <div className="flex flex-col justify-between gap-5 border-t border-slate-200 pt-6 lg:border-l lg:border-t-0 lg:pl-6 lg:pt-0 dark:border-slate-800">
              <div className="space-y-3">
                <div className="flex items-center gap-2 text-emerald-600 dark:text-emerald-400">
                  <CheckCircle2 className="h-4 w-4 shrink-0" />
                  <h3 className="text-sm font-bold uppercase tracking-wide">
                    {t(THIRTY_K_CHALLENGE.result.title)}
                  </h3>
                </div>
                <ul className="space-y-2.5 text-sm leading-relaxed text-slate-600 dark:text-slate-300">
                  {THIRTY_K_CHALLENGE.result.points[locale].map((point, idx) => (
                    <li key={idx} className="flex gap-2">
                      <span className="mt-2 h-1.5 w-1.5 shrink-0 rounded-full bg-emerald-500" />
                      <span>{point}</span>
                    </li>
                  ))}
                </ul>
              </div>

              {locale === 'zh-Hant' && (
                <div className="flex flex-wrap gap-2 pt-2">
                  {THIRTY_K_CHALLENGE.result.links.map((doc) => (
                    <a
                      key={doc.path}
                      href={doc.href}
                      target="_blank"
                      rel="noopener noreferrer"
                      className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-slate-50 px-3 py-1.5 text-xs font-medium text-slate-700 transition hover:border-sky-400 hover:text-sky-700 dark:border-slate-800 dark:bg-slate-950 dark:text-slate-300 dark:hover:border-sky-500 dark:hover:text-sky-300"
                    >
                      <FileText className="h-3.5 w-3.5" />
                      <span>{t(doc.label)}</span>
                      <ArrowUpRight className="h-3 w-3" />
                    </a>
                  ))}
                </div>
              )}
            </div>
          </div>
        </div>
      </div>
    </section>
  );
}
