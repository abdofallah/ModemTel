import { defineConfig } from 'astro/config';
import sitemap from '@astrojs/sitemap';
import { SITE } from './src/config';
import { DEFAULT_LOCALE, LOCALES } from './src/i18n/locales';

export default defineConfig({
  site: SITE.url,
  output: 'static',
  trailingSlash: 'always',
  devToolbar: { enabled: false },
  i18n: {
    defaultLocale: DEFAULT_LOCALE,
    locales: Object.keys(LOCALES),
    routing: { prefixDefaultLocale: false },
  },
  integrations: [
    sitemap({ filter: (page) => !new URL(page).pathname.startsWith('/404') }),
  ],
});
