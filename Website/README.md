# ModemTel website

The public website for ModemTel. It is a static Astro site with self-hosted fonts and no cookies. Visitor statistics are on only in the production build. The site's own JavaScript is `public/site.js`, for the theme and copy buttons, the GitHub star count and resting animations that are off screen.

## Requirements

- Bun 1.4 or newer
- Node 22.23.4 or newer

## Run and build

```sh
bun install --frozen-lockfile
bun run dev
bun run build
bun run verify
bun run preview
```

- `build` runs `astro check` first and writes the site to `dist`, without visitor statistics.
- `bun run build:production` does the same with the addresses and the Umami id of the public site. Publish only this build. The values are in `scripts/build-production.mjs`.
- `verify` checks the built pages for broken links and anchors, missing titles and descriptions, missing alt text, duplicate ids, heading order, files loaded from other servers, em dashes and phone numbers that are not reserved examples. It does not request links to other sites.

## Settings

Set these as environment variables when you build. The defaults are in `src/config.ts`.

| Variable | Default | Use |
|---|---|---|
| `SITE_URL` | `https://www.modemtel.com` | Canonical links, sitemap, robots.txt, social links and llms.txt |
| `DOCS_URL` | `https://docs.modemtel.com` | Every link to the documentation, and the redirect from `/docs/` |
| `UMAMI_WEBSITE_ID` | empty | Turns on visitor statistics. The production build sets it. While it is empty, the site has no statistics script |
| `UMAMI_URL` | `https://umami.badal.om/script.js` | Address of the Umami script |

The contact address, repository and operator name are in the same file.

## Where things are

| Path | Content |
|---|---|
| `src/i18n/en.ts` | All text on the site |
| `src/i18n/locales.ts` | Languages and text direction |
| `src/data/samples.ts` | Code samples |
| `src/data/calls.ts` | The steps in the two call diagrams |
| `src/data/changelog.ts` | Releases, newest first |
| `src/styles/global.css` | Colours, type and layout |
| `src/styles/visuals.css` | Drawings and animations |
| `src/data/art.ts` | Shapes for the drawings: waves, voices, rings and network cells |
| `src/data/features.ts` | Order of the feature sections on the home page |
| `public/brand` | Logo, icons and favicon. `src/components/Logo.astro` holds the same shapes |
| `src/pages` | Pages, `robots.txt` and `llms.txt` |
| `scripts/verify-site.mjs` | The check behind `bun run verify` |

Code samples must match the API controllers and models in this repository. Check them when the API changes.

## Colours in the drawings

| Colour | Meaning |
|---|---|
| Blue | ModemTel and your app |
| Coral | The person on the phone |
| Violet | The SIM, the modem and the mobile network |
| Amber | Running low, or cut off |
| Grey, dashed | Not there, or not confirmed |

Every animation is off for visitors who ask for reduced motion in their system settings. Signal rings must fit inside their drawing at their largest size, which is 1.14 times the radius.

## Speed

Sections below the first screen use `content-visibility: auto`, so phones draw them only when they come close. Anything that must reach outside its section by more than 1rem is cut off. If the address points to a place on the page, everything is drawn at once, because the jump would otherwise stop at the wrong position.

## GitHub stars

`public/site.js` asks the GitHub API for the star count and keeps it for the browser session. Phones do not show the button, so they do not ask. If the count is missing or zero, the button shows no number. Its space is reserved, so nothing moves. The privacy page describes the request.

## Statistics

The build adds `stats.js` only when `UMAMI_WEBSITE_ID` is set. It loads Umami only on the host name in `SITE_URL`, so never on localhost or a preview. It counts page views and clicks on elements with `data-umami-event`. The privacy page changes with the same setting.

## Feature sections

`features` in `src/i18n/en.ts` holds the feature sections on the home page. Each of `listen`, `record`, `key-numbers` and `data` has its own drawing in `src/components/Feature.astro`. Remove an entry to hide a section. Add one only after the feature was tested:

```ts
features: {
  listen: { title: '...', body: '...', points: ['...'], note: '...' },
}
```

## Add Arabic

1. Copy `src/i18n/en.ts` to `ar.ts`, translate it and give it the `Dictionary` type.
2. Add `ar` to `LOCALES` in `src/i18n/locales.ts` with `dir: 'rtl'`, and to `dictionaries` in `src/i18n/index.ts`.
3. Add an Arabic font to `public/fonts` and `global.css`. The current font files cover Latin only.
4. Add a language switch to the header, and check every page from right to left.

The pages are then built under `/ar/`, with `hreflang` links added automatically.

## Hosting

Upload the content of `dist` to any static host, with HTTPS. `public/.htaccess` is copied into it. On Apache it adds the 404 page, the redirect from `modemtel.com` to `www.modemtel.com`, the redirect from `/docs`, compression and cache times. Its two addresses are written in the file, so change them there if `SITE_URL` or `DOCS_URL` changes.

Other servers ignore that file. The site still works, and `/docs/` forwards through a small page, but you must set up the same things there yourself.

If a page answers with error 500 after the upload, your Apache forbids a directive in that file. Delete `.htaccess` and the site works again. It needs `AllowOverride FileInfo` or `All`.

Styles are part of each page. Scripts get a new address when they change, so a server may cache them for a year. The files in `public/fonts` and `public/brand` do not. Give a changed file a new name.

