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
pnpm check:code
```

`check:content` looks for broken links, missing pages, broken references in the OpenAPI file, and em dashes. Add `--external` to check links to other sites too.

`check:code` compares the pages with the code of ModemTel, both ways: endpoints, fields, webhook events, settings, and the names and labels in the text. It also lists dashboard texts that no page uses.

## How to publish

The site is a set of static files. The web server needs no Node.js, database or secrets.

1. Run `pnpm install` and `pnpm build`. The finished site is in the folder `out`.
2. Run `pnpm start` and look at it on `http://localhost:5000`. For another port, run `node scripts/serve.mjs 5001`.
3. Upload everything inside `out` to the top folder of the web server. Upload the contents, not the folder itself, and include the hidden file `.htaccess`.
4. Some days later, delete old files on the server that are not in the new `out`. Pages that are still open in a browser can need them until then.

The web server must:

- serve `index.html` for a folder
- redirect an address without a slash at the end to the one with it, for example `/intro` to `/intro/`
- serve `404.html`, with the status 404, for an unknown address
- use HTTPS, because the copy buttons do not work without it
- compress text files. The search file is about 2 MB, and about 400 KB when compressed.

The site must be at the top of its domain, not in a subfolder. The domain is set in `src/lib/site.ts`. Build again after you change it.

### Apache

The file `.htaccess` has all settings except HTTPS. Apache must allow it with `AllowOverride All`. Settings of modules that are not installed are skipped.

If every page answers with error 500, Apache does not allow these settings. Set `AllowOverride All` for the domain. The quick way is to delete `.htaccess`. The pages then work again, but without our 404 page, compression and cache times.

### nginx

nginx does not read `.htaccess`. Put these lines into the `server` block and change the path:

```nginx
root /path/to/out;
index index.html;
charset utf-8;
absolute_redirect off;
error_page 404 /404.html;

gzip on;
gzip_vary on;
gzip_proxied any;
gzip_types text/plain text/css text/javascript application/javascript application/json image/svg+xml;

add_header Cache-Control "no-cache";

location = / {
    return 302 /intro/;
}
location ^~ /_next/static/ {
    add_header Cache-Control "public, max-age=31536000, immutable";
}
location ~ \.(ico|png|svg)$ {
    add_header Cache-Control "public, max-age=86400";
}
location ~ \.md$ {
    default_type text/plain;
}
location ~ /\.ht {
    return 404;
}
```

nginx adds the slash to the address of a folder by itself.

### VestaCP

The standard templates put nginx in front of Apache. Apache then reads `.htaccess`, but nginx sends some file types itself and lets browsers keep them for years. The list is in the field **Proxy Extensions** of the web domain.

- Remove `txt` from that list. The page data is in `.txt` files and changes with every version. If it stays in the list, the site still works, but links can load slower after an update.
- With the proxy template `caching`, visitors can get old pages for up to 15 minutes after an update.
- If the server has no Apache, use a template with the nginx lines above.

The file `.htaccess` was tested with Apache 2.4. The nginx lines and the VestaCP notes were written from the public templates and not tested on a real server.

## After every version

1. Run `pnpm check:code` and correct every difference.
2. Look at the listed dashboard texts. Add what a reader needs to know.
3. Read the changes since the last version and search the pages for sentences that are now wrong, above all "not tested", "cannot" and "not yet".
4. Update the test results on the page `intro/index.mdx` and in the main README.

## Where things are

| Path              | Contents                                                                          |
| ----------------- | --------------------------------------------------------------------------------- |
| `content/docs`    | The pages                                                                         |
| `openapi/v1.json` | The public API. The API reference pages are made from it.                         |
| `examples`        | The example app in C#, JavaScript and Python. The docs page includes these files. |
| `src/lib/site.ts` | The site's address, name and description                                          |
| `src/lib/i18n.ts` | The languages                                                                     |

When an API controller changes, update `openapi/v1.json` too.
