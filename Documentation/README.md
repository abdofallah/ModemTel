# ModemTel documentation

The source of the ModemTel documentation site, made with [Next.js](https://nextjs.org) and [Fumadocs](https://fumadocs.dev).

## Run it

You need Node.js and pnpm. No configuration or secrets are needed.

```bash
pnpm install
pnpm dev
```

Open `http://localhost:4000`.

## Check a change

```bash
pnpm types:check
pnpm build
pnpm check:content
```

`check:content` looks for broken links, missing pages, broken references in the OpenAPI file, and em dashes. Add `--external` to check links to other sites too.

## Where things are

| Path              | Contents                                                                          |
| ----------------- | --------------------------------------------------------------------------------- |
| `content/docs`    | The pages                                                                         |
| `openapi/v1.json` | The public API. The API reference pages are made from it.                         |
| `examples`        | The example app in C#, JavaScript and Python. The docs page includes these files. |
| `src/lib/site.ts` | The site's address, name and description                                          |
| `src/lib/i18n.ts` | The languages                                                                     |

When an API controller changes, update `openapi/v1.json` too.
