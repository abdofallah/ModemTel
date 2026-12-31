import { existsSync, readdirSync, readFileSync } from "node:fs";
import { dirname, extname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const project = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const repository = resolve(project, "..");
const contentRoot = join(project, "content", "docs");
const checkExternal = process.argv.includes("--external");
const problems = [];

const skippedFolders = new Set([
  "node_modules",
  ".next",
  "out",
  ".tools",
  ".source",
  "bin",
  "obj",
  "__pycache__",
]);
const textFiles = new Set([
  ".mdx",
  ".md",
  ".json",
  ".ts",
  ".tsx",
  ".mjs",
  ".css",
  ".cs",
  ".py",
  ".txt",
  ".yaml",
  ".csproj",
]);

function walk(folder) {
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    if (skippedFolders.has(entry.name)) return [];
    const path = join(folder, entry.name);
    return entry.isDirectory() ? walk(path) : [path];
  });
}

function report(file, index, text, message) {
  const line = text.slice(0, index).split("\n").length;
  problems.push(
    `${relative(repository, file).replaceAll("\\", "/")}:${line} ${message}`,
  );
}

function slug(heading, seen) {
  const base = heading
    .replace(/`([^`]*)`/g, "$1")
    .replace(/\[([^\]]*)\]\([^)]*\)/g, "$1")
    .replace(/[*_]{1,2}([^*_]+)[*_]{1,2}/g, "$1")
    .trim()
    .toLowerCase()
    .replace(/[^\p{L}\p{M}\p{N}\p{Pc}\- ]/gu, "")
    .replaceAll(" ", "-");
  const count = seen.get(base) ?? 0;
  seen.set(base, count + 1);
  return count ? `${base}-${count}` : base;
}

function blank(text, pattern) {
  return text.replace(pattern, (match) => match.replace(/[^\n]/g, " "));
}

const pages = new Map();
const documents = [];

for (const file of walk(contentRoot).filter(
  (path) => extname(path) === ".mdx",
)) {
  const text = readFileSync(file, "utf8").replaceAll("\r\n", "\n");
  const prose = blank(text, /^```[\s\S]*?^```/gm);
  const route = `/${relative(contentRoot, file)
    .replaceAll("\\", "/")
    .replace(/\.mdx$/, "")
    .replace(/(^|\/)index$/, "")}`;
  const seen = new Map();
  const anchors = new Set(
    [...prose.matchAll(/^#{1,6} (.+)$/gm)].map((match) => slug(match[1], seen)),
  );
  pages.set(route, anchors);
  documents.push({ file, text, prose });

  for (const key of ["title", "description"]) {
    if (!new RegExp(`^${key}: .+$`, "m").test(text))
      report(file, 0, text, `has no ${key}`);
  }
}

const schema = JSON.parse(
  readFileSync(join(project, "openapi", "v1.json"), "utf8"),
);
const operationIds = new Set();
for (const [path, item] of Object.entries(schema.paths)) {
  for (const [method, operation] of Object.entries(item)) {
    if (operationIds.has(operation.operationId))
      problems.push(
        `openapi/v1.json repeats operationId ${operation.operationId}`,
      );
    operationIds.add(operation.operationId);
    const tag = operation.tags?.[0]?.toLowerCase().replaceAll(" ", "-");
    if (!tag || !operation.operationId)
      problems.push(
        `openapi/v1.json ${method} ${path} needs a tag and an operationId`,
      );
    pages.set(`/api-reference/v1/${tag}/${operation.operationId}`, new Set());
  }
}
for (const match of JSON.stringify(schema).matchAll(/"\$ref":"#\/([^"]+)"/g)) {
  const target = match[1]
    .split("/")
    .reduce((node, part) => node?.[part], schema);
  if (!target)
    problems.push(`openapi/v1.json has a broken reference: ${match[1]}`);
}

for (const file of walk(contentRoot).filter((path) =>
  path.endsWith("meta.json"),
)) {
  const folder = dirname(file);
  for (const page of JSON.parse(readFileSync(file, "utf8")).pages ?? []) {
    if (page.startsWith("---") || page.startsWith("...")) continue;
    const route = `/${relative(contentRoot, join(folder, page)).replaceAll("\\", "/")}`;
    const isGenerated = [...pages.keys()].some((key) =>
      key.startsWith(`${route}/`),
    );
    if (
      !isGenerated &&
      !existsSync(join(folder, page)) &&
      !existsSync(join(folder, `${page}.mdx`))
    ) {
      problems.push(
        `${relative(repository, file).replaceAll("\\", "/")} lists a missing page: ${page}`,
      );
    }
  }
}

const rootDocuments = [
  "README.md",
  "CONTRIBUTING.md",
  "SECURITY.md",
  "CODE_OF_CONDUCT.md",
  "Documentation/README.md",
]
  .map((name) => join(repository, name))
  .filter(existsSync);
for (const file of rootDocuments) {
  const text = readFileSync(file, "utf8").replaceAll("\r\n", "\n");
  documents.push({ file, text, prose: blank(text, /^```[\s\S]*?^```/gm) });
}

const external = new Map();
let linkCount = 0;
for (const { file, prose } of documents) {
  const searchable = blank(prose, /`[^`\n]*`/g);
  const links = [
    ...searchable.matchAll(/\]\(([^)\s]+)\)/g),
    ...searchable.matchAll(/(?:href|src)="([^"]+)"/g),
  ];
  for (const match of links) {
    linkCount += 1;
    const link = match[1];
    if (/^https?:\/\//.test(link)) {
      external.set(link, [...(external.get(link) ?? []), file]);
      continue;
    }
    if (link.startsWith("mailto:")) continue;

    const [path, anchor] = link.split("#");
    if (extname(file) === ".md") {
      if (path && !existsSync(join(dirname(file), path)))
        report(file, match.index, prose, `broken link: ${link}`);
      continue;
    }
    if (path && !path.startsWith("/")) {
      report(file, match.index, prose, `link must start with a slash: ${link}`);
      continue;
    }
    const own = `/${relative(contentRoot, file)
      .replaceAll("\\", "/")
      .replace(/\.mdx$/, "")
      .replace(/(^|\/)index$/, "")}`;
    const target = path || own;
    if (existsSync(join(project, "public", target)) && extname(target))
      continue;
    if (!pages.has(target))
      report(file, match.index, prose, `broken link: ${link}`);
    else if (anchor && !pages.get(target).has(anchor))
      report(file, match.index, prose, `missing heading: ${link}`);
  }
}

for (const { file, text } of documents) {
  for (const match of text.matchAll(/<include[^>]*>([^<]+)<\/include>/g)) {
    if (!existsSync(join(project, match[1].trim())))
      report(file, match.index, text, `missing included file: ${match[1]}`);
  }
}

const dashes = /[\u2013\u2014]|&[mn]dash;/g;
const scanned = [
  ...walk(project).filter(
    (path) => textFiles.has(extname(path)) && !path.endsWith("pnpm-lock.yaml"),
  ),
  ...rootDocuments,
];
for (const file of new Set(scanned)) {
  const text = readFileSync(file, "utf8");
  if (file === fileURLToPath(import.meta.url)) continue;
  for (const match of text.matchAll(dashes))
    report(file, match.index, text, "has an em dash or en dash");
}

if (checkExternal) {
  for (const [link, files] of external) {
    try {
      const response = await fetch(link, {
        redirect: "follow",
        signal: AbortSignal.timeout(15000),
      });
      if (!response.ok)
        problems.push(
          `${link} returned ${response.status}, used in ${relative(repository, files[0])}`,
        );
    } catch (error) {
      problems.push(
        `${link} failed: ${error.message}, used in ${relative(repository, files[0])}`,
      );
    }
  }
}

console.log(
  `Checked ${pages.size} pages, ${linkCount} links and ${new Set(scanned).size} files.`,
);
console.log(
  checkExternal
    ? `Checked ${external.size} external links.`
    : `Skipped ${external.size} external links. Use --external to check them.`,
);
if (problems.length) {
  console.error(problems.join("\n"));
  process.exitCode = 1;
} else {
  console.log("No problems found.");
}
