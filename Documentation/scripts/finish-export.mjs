import {
  cpSync,
  existsSync,
  readdirSync,
  readFileSync,
  renameSync,
  rmSync,
  writeFileSync,
} from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

// Next.js writes every page below its language, for example out/en/intro.
// This gives the files the addresses that the site uses.
const project = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const out = join(project, "out");

function readConstant(file, name) {
  const text = readFileSync(join(project, file), "utf8");
  const value = text.match(new RegExp(`export const ${name} = "([^"]+)"`))?.[1];
  if (!value) throw new Error(`${file} has no ${name}`);
  return value;
}

const language = readConstant("src/lib/i18n.ts", "defaultLanguage");
const siteUrl = readConstant("src/lib/site.ts", "siteUrl");
const siteName = readConstant("src/lib/site.ts", "siteName");

// The browser asks for page data as "__next.a.b.txt". A build on Windows writes
// "__next.a/b.txt" instead, so the folders become a part of the name.
function flatten(folder, target, prefix) {
  for (const entry of readdirSync(folder, { withFileTypes: true })) {
    const path = join(folder, entry.name);
    const name = `${prefix}.${entry.name}`;
    if (entry.isDirectory()) flatten(path, target, name);
    else renameSync(path, join(target, name));
  }
  rmSync(folder, { recursive: true });
}

function fixPageData(folder) {
  for (const entry of readdirSync(folder, { withFileTypes: true })) {
    if (!entry.isDirectory()) continue;
    const path = join(folder, entry.name);
    if (entry.name.startsWith("__next.")) flatten(path, folder, entry.name);
    else fixPageData(path);
  }
}

fixPageData(out);

// Pages of the default language have no language in their address.
for (const name of readdirSync(join(out, language))) {
  const target = join(out, name);
  if (existsSync(target)) throw new Error(`${target} exists already`);
  renameSync(join(out, language, name), target);
}

// The Markdown copies keep the language, for example /en/build/audio.md.
cpSync(join(out, "llms.md/docs"), out, { recursive: true });
rmSync(join(out, "llms.md"), { recursive: true });

writeFileSync(
  join(out, "index.html"),
  `<!doctype html>
<html lang="${language}">
<head>
<meta charset="utf-8">
<title>${siteName}</title>
<meta http-equiv="refresh" content="0; url=/intro/">
<link rel="canonical" href="${siteUrl}/intro/">
</head>
<body><a href="/intro/">${siteName}</a></body>
</html>
`,
);

console.log(`The site is ready in ${out}`);
