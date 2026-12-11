import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import type { Locale, LocalizedText } from '../types/site';

interface LocaleContextValue {
  locale: Locale;
  setLocale: (locale: Locale) => void;
  toggleLocale: () => void;
  t: (text: LocalizedText) => string;
}

const STORAGE_KEY = 'ksg-locale';

const LocaleContext = createContext<LocaleContextValue | null>(null);

function readInitialLocale(): Locale {
  if (typeof window === 'undefined') return 'zh-Hant';
  try {
    const stored = window.localStorage.getItem(STORAGE_KEY);
    if (stored === 'zh-Hant' || stored === 'en') return stored;
  } catch {
    // Ignore storage errors in restricted browsing modes.
  }
  return navigator.language.toLowerCase().startsWith('zh') ? 'zh-Hant' : 'en';
}

export function LocaleProvider({ children }: { children: ReactNode }) {
  const [locale, setLocaleState] = useState<Locale>(readInitialLocale);

  useEffect(() => {
    document.documentElement.lang = locale;
    try {
      window.localStorage.setItem(STORAGE_KEY, locale);
    } catch {
      // Ignore storage errors in restricted browsing modes.
    }
  }, [locale]);

  const setLocale = (next: Locale) => setLocaleState(next);
  const toggleLocale = () => setLocaleState((prev) => (prev === 'zh-Hant' ? 'en' : 'zh-Hant'));
  const t = (text: LocalizedText) => text[locale];

  return (
    <LocaleContext.Provider value={{ locale, setLocale, toggleLocale, t }}>
      {children}
    </LocaleContext.Provider>
  );
}

export function useLocale(): LocaleContextValue {
  const ctx = useContext(LocaleContext);
  if (!ctx) throw new Error('useLocale must be used within LocaleProvider');
  return ctx;
}
