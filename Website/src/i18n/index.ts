import { SITE } from '../config';
import { en, type Dictionary } from './en';
import { DEFAULT_LOCALE, LOCALES, type Locale } from './locales';

const dictionaries: Record<Locale, Dictionary> = { en };

const linkTargets: Record<string, string> = {
  repo: SITE.repo,
  issues: SITE.repoIssues,
  commits: SITE.repoCommits,
  security: SITE.securityReport,
  licence: SITE.licence,
  operator: SITE.operatorUrl,
};

export const dictionary = (locale: Locale) => dictionaries[locale];

export const localeFrom = (param: string | undefined): Locale =>
  param && param in LOCALES ? (param as Locale) : DEFAULT_LOCALE;

export const localePaths = () =>
  (Object.keys(LOCALES) as Locale[]).map((locale) => ({
    params: { lang: locale === DEFAULT_LOCALE ? undefined : locale },
  }));

export const localePath = (locale: Locale, path: string) =>
  locale === DEFAULT_LOCALE ? path : `/${locale}${path}`;

const escapeHtml = (text: string) =>
  text.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;');

const resolveHref = (target: string, locale: Locale) => {
  if (target.startsWith('/')) return localePath(locale, target);
  if (target.startsWith('#')) return target;
  const href = linkTargets[target];
  if (!href) throw new Error(`Unknown link target: ${target}`);
  return href;
};

export const rich = (text: string, locale: Locale) =>
  escapeHtml(text)
    .replaceAll('{email}', `<a href="mailto:${SITE.email}">${SITE.email}</a>`)
    .replace(/`([^`]+)`/g, '<code dir="ltr">$1</code>')
    .replace(/\[([^\]]+)\]\(([^)]+)\)/g, (_, label: string, target: string) => `<a href="${resolveHref(target, locale)}">${label}</a>`);
