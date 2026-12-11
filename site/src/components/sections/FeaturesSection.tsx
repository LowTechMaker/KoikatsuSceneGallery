import { ArrowUpRight } from 'lucide-react';
import { useLocale } from '../../context/LocaleContext';
import { useTheme } from '../../context/ThemeContext';
import { FEATURE_SLOTS } from '../../data/slots';

interface FeaturesSectionProps {
  activeFeatureId: string;
  onSelectFeature: (featureId: string) => void;
  onInspectInArchitecture: (featureId: string) => void;
}

export function FeaturesSection({
  activeFeatureId,
  onSelectFeature,
  onInspectInArchitecture,
}: FeaturesSectionProps) {
  const { locale } = useLocale();
  const { resolvedTheme } = useTheme();
  const isChinese = locale === 'zh-Hant';
  const activeFeature = FEATURE_SLOTS.find((item) => item.id === activeFeatureId) ?? FEATURE_SLOTS[0];

  return (
    <section
      id="features"
      aria-labelledby="features-heading"
      className="scroll-mt-20 border-b border-slate-200/80 py-16 sm:py-24 dark:border-slate-800/80"
    >
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        <h2 id="features-heading" className="mb-3 text-3xl font-bold tracking-tight sm:text-4xl">
          {isChinese ? '探索 App 功能' : 'Explore the app'}
        </h2>
        <p className="mb-8 max-w-2xl text-slate-600 dark:text-slate-300">
          {isChinese
            ? '從整理本機收藏、匯入新場景，到開啟遊戲與 Studio。'
            : 'Organize your local collection, import new scenes, and launch the game or Studio.'}
        </p>

        <div className="grid items-start gap-6 lg:grid-cols-12">
          <div className="grid gap-3 sm:grid-cols-2 lg:col-span-4 lg:grid-cols-1">
            {FEATURE_SLOTS.map((feature) => {
              const isActive = feature.id === activeFeature.id;
              return (
                <button
                  key={feature.id}
                  type="button"
                  aria-pressed={isActive}
                  aria-controls="feature-detail"
                  onClick={() => onSelectFeature(feature.id)}
                  className={`rounded-xl border p-4 text-left transition focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-sky-500 ${
                    isActive
                      ? 'border-sky-500 bg-sky-500/5 ring-1 ring-sky-500/30 dark:border-sky-400 dark:bg-sky-400/10'
                      : 'border-slate-200 bg-white hover:border-slate-400 dark:border-slate-800 dark:bg-slate-900/60 dark:hover:border-slate-600'
                  }`}
                >
                  <span className="block font-semibold">{feature.title[locale]}</span>
                  <span className="mt-1 block text-sm leading-relaxed text-slate-600 dark:text-slate-300">
                    {feature.summary[locale]}
                  </span>
                </button>
              );
            })}
          </div>

          <article
            id="feature-detail"
            aria-labelledby="feature-title"
            className="min-w-0 overflow-hidden rounded-2xl border border-slate-200 bg-white shadow-xs lg:col-span-8 dark:border-slate-800 dark:bg-slate-900/60"
          >
            <a
              href={activeFeature.screenshot[resolvedTheme]}
              aria-label={isChinese ? '查看原尺寸截圖' : 'View full-size screenshot'}
              className="block focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-sky-500"
            >
              <img
                src={activeFeature.screenshot[resolvedTheme]}
                width={activeFeature.screenshotSize.width}
                height={activeFeature.screenshotSize.height}
                loading="lazy"
                decoding="async"
                alt={activeFeature.screenshotAlt[locale]}
                className="h-auto w-full border-b border-slate-200 dark:border-slate-800"
              />
            </a>
            <div className="space-y-4 p-5 sm:p-6">
              <div aria-live="polite" aria-atomic="true" className="space-y-2">
                <h3 id="feature-title" className="text-xl font-semibold">
                  {activeFeature.title[locale]}
                </h3>
                <p className="leading-relaxed text-slate-600 dark:text-slate-300">
                  {activeFeature.description[locale]}
                </p>
              </div>
              <button
                type="button"
                onClick={() => onInspectInArchitecture(activeFeature.id)}
                className="inline-flex items-center gap-1.5 rounded-lg border border-sky-500/40 bg-sky-500/10 px-3 py-1.5 text-sm font-medium text-sky-700 transition hover:bg-sky-500/20 dark:text-sky-300"
              >
                {isChinese ? '在架構圖查看相關模組' : 'View related modules in the architecture'}
                <ArrowUpRight aria-hidden="true" className="h-4 w-4" />
              </button>
            </div>
          </article>
        </div>
      </div>
    </section>
  );
}
