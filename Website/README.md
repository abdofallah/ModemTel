# ModemTel website

The public website for ModemTel. It is a static Astro site with self-hosted fonts and no cookies. Visitor statistics are off unless you set an id. The site's own JavaScript is `public/site.js`, for the theme, pause and copy buttons and for resting animations that are off screen.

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

- `build` runs `astro check` first and writes the site to `dist`.
- `verify` checks the built pages for broken links and anchors, missing titles and descriptions, missing alt text, duplicate ids, heading order, files loaded from other servers, em dashes and phone numbers that are not reserved examples. It does not request links to other sites.

## Settings

Set these as environment variables when you build. The defaults are in `src/config.ts`.

| Variable | Default | Use |
|---|---|---|
| `SITE_URL` | `https://www.modemtel.com` | Canonical links, sitemap, robots.txt, social links and llms.txt |
| `DOCS_URL` | empty | Shows a link to the full documentation. Leave it empty until that site exists |
| `ISSUE_NOTES_URL` | empty | Shows a link to the known modem problems. Leave it empty until those notes are public |
| `UMAMI_WEBSITE_ID` | empty | Turns on visitor statistics. While it is empty, the site has no statistics script |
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

Every animation stops with the pause button in the header and is off for visitors who ask for reduced motion.

## Statistics

The build adds `stats.js` only when `UMAMI_WEBSITE_ID` is set. It loads Umami only on the host name in `SITE_URL`, so never on localhost or a preview. It counts page views and clicks on elements with `data-umami-event`. The privacy page changes with the same setting.

## Publish a prepared feature

`features` in `src/i18n/en.ts` holds the feature sections on the home page. `key-numbers` is published. Drawings also exist for `listen`, `record` and `data`. Add an entry to show one, only after it was tested:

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

Upload `dist` to any static host. Serve `404.html` for unknown addresses, and redirect the bare domain to the address in `SITE_URL`.

Read `OWNER-REVIEW.md` before publishing.
