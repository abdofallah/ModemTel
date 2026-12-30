export const DEFAULT_LOCALE = 'en';

export const LOCALES = {
  en: { htmlLang: 'en', dir: 'ltr', ogLocale: 'en_US' },
} as const;

export type Locale = keyof typeof LOCALES;
