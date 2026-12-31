import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const dist = path.join(root, 'dist');
const problems = [];

if (!fs.existsSync(dist)) {
  console.error('dist does not exist. Run the build first.');
  process.exit(1);
}

const walk = (dir) =>
  fs.readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const full = path.join(dir, entry.name);
    return entry.isDirectory() ? walk(full) : [full];
  });

const files = walk(dist);
const urlOf = (file) => `/${path.relative(dist, file).replaceAll('\\', '/')}`.replace(/index\.html$/, '');
const redirects = ['/docs/'];
const pages = files
  .filter((file) => file.endsWith('.html') && !redirects.includes(urlOf(file)))
  .map((file) => ({ url: urlOf(file), html: fs.readFileSync(file, 'utf8') }));
const known = new Set(files.map((file) => urlOf(file)));
const attr = (tag, name) => tag.match(new RegExp(`\\s${name}(?:="([^"]*)"|(?=[\\s>/]))`))?.slice(0, 2);
const value = (tag, name) => attr(tag, name)?.[1];
const report = (url, text) => problems.push(`${url}: ${text}`);
const idsOf = (html) => [...html.matchAll(/<[a-z][^>]*?\sid="([^"]*)"/gi)].map((match) => match[1]);
const ids = new Map(pages.map((page) => [page.url, new Set(idsOf(page.html))]));

const home = pages.find((page) => page.url === '/');
const canonicalOf = (html) => value(html.match(/<link rel="canonical"[^>]*>/)?.[0] ?? '', 'href');
const origin = new URL(canonicalOf(home?.html ?? '') ?? 'https://missing.invalid').origin;
const seen = { title: new Map(), description: new Map() };
const external = new Set();
const expected = ['/', '/how-it-works/', '/hardware/', '/hd-voice/', '/use-cases/', '/changelog/', '/contact/', '/privacy/', '/terms/', '/404.html'];

for (const url of expected) if (!known.has(url)) report(url, 'page is missing');
for (const name of ['/robots.txt', '/llms.txt', '/sitemap-index.xml', '/og.png', '/brand/favicon.ico']) {
  if (!known.has(name)) report(name, 'file is missing');
}

for (const url of redirects) {
  const file = files.find((item) => urlOf(item) === url);
  if (!file) {
    report(url, 'redirect is missing');
    continue;
  }
  const html = fs.readFileSync(file, 'utf8');
  const target = value(html.match(/<meta http-equiv="refresh"[^>]*>/)?.[0] ?? '', 'content')?.match(/^0;url=(https:\/\/\S+)$/)?.[1];
  if (!target) report(url, 'does not redirect');
  else if (!html.includes(`<a href="${target}"`)) report(url, 'has no link to the new address');
  if (!html.includes('content="noindex"')) report(url, 'redirect is not marked noindex');
}

for (const { url, html } of pages) {
  const isError = url === '/404.html';
  const title = html.match(/<title>([^<]*)<\/title>/)?.[1]?.trim();
  const description = value(html.match(/<meta name="description"[^>]*>/)?.[0] ?? '', 'content');

  for (const [name, text, max] of [['title', title, 65], ['description', description, 165]]) {
    if (!text) report(url, `${name} is missing`);
    else {
      if (text.length > max) report(url, `${name} has ${text.length} characters, more than ${max}`);
      if (seen[name].has(text)) report(url, `${name} is the same as on ${seen[name].get(text)}`);
      seen[name].set(text, url);
    }
  }

  if (!/<html[^>]*\slang="[a-z]/.test(html)) report(url, 'html has no lang');
  if (!/<html[^>]*\sdir="(ltr|rtl)"/.test(html)) report(url, 'html has no dir');
  if (!/<main[\s>]/.test(html)) report(url, 'main is missing');
  if (!isError) {
    if (canonicalOf(html) !== origin + url) report(url, `canonical is ${canonicalOf(html)}`);
    for (const property of ['og:title', 'og:description', 'og:url', 'og:image']) {
      if (!html.includes(`property="${property}"`)) report(url, `${property} is missing`);
    }
  }

  const duplicates = idsOf(html).filter((id, index, all) => all.indexOf(id) !== index);
  if (duplicates.length) report(url, `duplicate ids: ${[...new Set(duplicates)].join(', ')}`);

  const headings = [...html.matchAll(/<h([1-6])[\s>]/g)].map((match) => Number(match[1]));
  if (headings.filter((level) => level === 1).length !== 1) report(url, 'needs exactly one h1');
  headings.forEach((level, index) => {
    if (index && level > headings[index - 1] + 1) report(url, `heading level jumps from h${headings[index - 1]} to h${level}`);
  });

  for (const [tag] of html.matchAll(/<img\s[^>]*>/g)) if (!attr(tag, 'alt')) report(url, `image without alt: ${tag}`);
  for (const [tag] of html.matchAll(/<svg\s[^>]*>/g)) {
    if (value(tag, 'aria-hidden') !== 'true' && !value(tag, 'aria-label')) report(url, 'svg without a label');
  }
  for (const [, json] of html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)) {
    try {
      JSON.parse(json);
    } catch {
      report(url, 'structured data is not valid JSON');
    }
  }

  for (const [tag, element] of html.matchAll(/<(a|link|script|img|source|iframe|video|audio)\s[^>]*>/g)) {
    const target = (value(tag, 'href') ?? value(tag, 'src'))?.replaceAll('&amp;', '&');
    if (target === undefined) {
      if (element === 'a') report(url, 'link without href');
      continue;
    }
    if (!target) {
      report(url, `empty address in ${tag}`);
      continue;
    }
    if (target.startsWith('mailto:')) continue;
    const resolved = new URL(target, origin + (isError ? '/' : url));
    if (resolved.origin !== origin) {
      if (element === 'a') external.add(resolved.href);
      else report(url, `loads from another server: ${target}`);
      continue;
    }
    if (!known.has(resolved.pathname)) {
      report(url, `broken link: ${target}`);
      continue;
    }
    const hash = decodeURIComponent(resolved.hash.slice(1));
    if (hash && !ids.get(resolved.pathname)?.has(hash)) report(url, `missing anchor: ${target}`);
  }
}

for (const file of files.filter((name) => /\.(html|txt|xml|css|js|svg)$/.test(name))) {
  const text = fs.readFileSync(file, 'utf8');
  const url = urlOf(file);
  if (/\u2014|&mdash;|&#8212;|&#x2014;/i.test(text)) report(url, 'em dash');
  if (/\{[a-z]+\}/.test(text) && file.endsWith('.html') && text.includes('{email}')) report(url, 'unfilled placeholder');
  if (/lorem ipsum|\bTODO\b/i.test(text)) report(url, 'unfinished text');
  if (/open[- ]source/i.test(text)) report(url, 'calls the project open source');
  if (/cbe54e|e2f58c|566021|7a8c1e|070707/i.test(text)) report(url, 'uses a colour from the old theme');
  for (const [number] of text.matchAll(/\+\d{9,15}\b/g)) {
    if (!/^\+120255501\d\d$/.test(number)) report(url, `phone number is not a reserved example: ${number}`);
  }
  if (/\.(css|html)$/.test(file)) {
    for (const [, target] of text.matchAll(/url\(["']?([^"')]+)/g)) {
      if (!/^(data:|#)/.test(target) && !known.has(target)) report(url, `stylesheet asset not found: ${target}`);
    }
  }
}

const sitemap = files.filter((file) => /sitemap-\d+\.xml$/.test(file)).map((file) => fs.readFileSync(file, 'utf8')).join('');
const listed = [...sitemap.matchAll(/<loc>([^<]+)<\/loc>/g)].map((match) => new URL(match[1]).pathname);
for (const url of expected.filter((item) => item !== '/404.html')) if (!listed.includes(url)) report(url, 'not in the sitemap');
for (const url of listed) if (!expected.includes(url)) report(url, 'does not belong in the sitemap');

console.log(`${pages.length} pages checked, ${listed.length} in the sitemap`);
console.log(`Links to other sites, not requested:\n${[...external].sort().map((url) => `  ${url}`).join('\n')}`);
if (problems.length) {
  console.error(`\n${problems.length} problems:\n${problems.map((item) => `  ${item}`).join('\n')}`);
  process.exit(1);
}
console.log('No problems found');
