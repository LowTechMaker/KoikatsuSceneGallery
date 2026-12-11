import { ArrowDown, ArrowRight, Sparkles } from 'lucide-react';
import heroLight from '../../assets/screenshots/hero-light.webp';
import heroDark from '../../assets/screenshots/hero-dark.webp';
import { useLocale } from '../../context/LocaleContext';
import { useTheme } from '../../context/ThemeContext';
import { HERO_CONTENT, OVERVIEW_CARDS } from '../../data/overview';

export function HeroOverviewSection() {
  const { locale, t } = useLocale();
  const { resolvedTheme } = useTheme();
  const heroScreenshot = resolvedTheme === 'dark' ? heroDark : heroLight;
  const isChinese = locale === 'zh-Hant';

  return (
    <section
      id="hero"
      className="scroll-mt-20 border-b border-slate-200/80 py-16 sm:py-24 dark:border-slate-800/80"
    >
      <div className="mx-auto max-w-6xl px-4 sm:px-6">
        <div className="mb-6">
          <span className="font-mono text-xs font-semibold uppercase tracking-widest text-sky-600 dark:text-sky-400">
            01 — Overview
          </span>
        </div>

        <div className="grid gap-10 lg:grid-cols-12 lg:items-center">
          <div className="space-y-5 lg:col-span-6">
            <div className="inline-flex items-center gap-2 rounded-full border border-sky-500/30 bg-sky-500/10 px-3 py-1 font-mono text-xs font-medium text-sky-700 dark:border-sky-400/30 dark:text-sky-300">
              <Sparkles className="h-3.5 w-3.5" />
              <span>{t(HERO_CONTENT.badge)}</span>
            </div>

            <h1 className="text-4xl font-extrabold tracking-tight text-slate-950 sm:text-5xl dark:text-white">
              {HERO_CONTENT.title}
            </h1>

            <p className="text-base leading-relaxed text-slate-600 sm:text-lg dark:text-slate-300">
              {t(HERO_CONTENT.tagline)}
            </p>

            <div className="flex flex-wrap gap-3 pt-1">
              <button
                type="button"
                onClick={() =>
                  document.getElementById('features')?.scrollIntoView({ behavior: 'smooth' })
                }
                className="inline-flex cursor-pointer items-center gap-2 rounded-xl bg-slate-950 px-5 py-3 text-sm font-semibold text-white transition hover:bg-slate-800 dark:bg-white dark:text-slate-950 dark:hover:bg-slate-200"
              >
                <span>{t(HERO_CONTENT.ctaPrimary)}</span>
                <ArrowDown className="h-4 w-4" />
              </button>
              <a
                href="#/architecture"
                className="inline-flex items-center gap-2 rounded-xl border border-slate-200 bg-white px-5 py-3 text-sm font-semibold text-slate-700 transition hover:border-slate-300 hover:bg-slate-50 dark:border-slate-800 dark:bg-slate-900 dark:text-slate-200 dark:hover:border-slate-700 dark:hover:bg-slate-800"
              >
                <span>{t(HERO_CONTENT.ctaSecondary)}</span>
                <ArrowRight className="h-4 w-4" />
              </a>
            </div>
          </div>

          <figure className="min-w-0 lg:col-span-6">
            <a
              href={heroScreenshot}
              aria-label={isChinese ? '查看原尺寸 App 主畫面' : 'View the full-size app screenshot'}
              className="block overflow-hidden rounded-2xl border border-slate-200 shadow-md transition hover:shadow-lg focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-sky-500 dark:border-slate-800"
            >
              <img
                src={heroScreenshot}
                width={1424}
                height={745}
                decoding="async"
                alt={
                  isChinese
                    ? 'Koikatsu Scene Gallery 的本機場景圖庫畫面'
                    : 'The local scene library in Koikatsu Scene Gallery'
                }
                className="h-auto w-full"
              />
            </a>
          </figure>
        </div>

        {/* Problem · Core Method · Contribution Strip */}
        <div className="mt-14 grid gap-4 md:grid-cols-3">
          {OVERVIEW_CARDS.map((card) => (
            <div
              key={card.id}
              className="rounded-2xl border border-slate-200 bg-white p-5 shadow-xs dark:border-slate-800 dark:bg-slate-900/60"
            >
              <div className="font-mono text-[11px] font-semibold uppercase tracking-wider text-sky-600 dark:text-sky-400">
                {t(card.eyebrow)}
              </div>
              <h2 className="mt-2 text-base font-bold text-slate-950 dark:text-white">
                {t(card.title)}
              </h2>
              <p className="mt-2 text-sm leading-relaxed text-slate-600 dark:text-slate-400">
                {t(card.body)}
              </p>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
