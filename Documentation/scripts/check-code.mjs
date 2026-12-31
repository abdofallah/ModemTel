import { existsSync, readdirSync, readFileSync } from "node:fs";
import { dirname, extname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";

// Compares the pages with the code, both ways. The folder of the code can be given:
// node scripts/check-code.mjs ../../another-copy
const project = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const repository = resolve(process.argv[2] ?? join(project, ".."));
const contentRoot = join(project, "content/docs");
const skippedFolders = new Set(["bin", "obj", "node_modules", "libs"]);
const problems = [];

// Bold text that is not a label of the dashboard.
const emphasis = new Set(["Before a call or message"]);
// Differences that wait for a final behaviour, as the full text of the problem.
const waiting = new Set([]);

function walk(folder) {
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    if (skippedFolders.has(entry.name)) return [];
    const path = join(folder, entry.name);
    return entry.isDirectory() ? walk(path) : [path];
  });
}

function read(paths) {
  return paths.map((path) => readFileSync(path, "utf8")).join("\n");
}

function matches(text, pattern) {
  return [...new Set([...text.matchAll(pattern)].map((match) => match[1]))];
}

function lowerFirst(name) {
  return name[0].toLowerCase() + name.slice(1);
}

const app = join(repository, "ModemTelApp");
if (!existsSync(app))
  throw new Error(`There is no ModemTelApp in ${repository}`);

const sources = ["MTCore", "MTInfrastructure", "ModemTelApp"].flatMap((name) =>
  walk(join(repository, name)),
);
const settingsFile = join(app, "appsettings.json");
const csharpFiles = sources.filter((path) => extname(path) === ".cs");
const viewFiles = sources.filter((path) => extname(path) === ".cshtml");
const csharp = read(csharpFiles);
const interfaceText = read([
  ...viewFiles,
  ...sources.filter((path) => extname(path) === ".js"),
]).replaceAll("&amp;", "&");
const dataFiles = sources.filter(
  (path) => extname(path) === ".json" && !/appsettings\.\w+\.json$/.test(path),
);
const code = `${csharp}\n${interfaceText}\n${read(dataFiles)}`;
const lowerCode = code.toLowerCase();

const pages = walk(contentRoot)
  .filter((path) => extname(path) === ".mdx")
  .map((path) => ({
    name: relative(contentRoot, path).replaceAll("\\", "/"),
    text: readFileSync(path, "utf8"),
  }));
const documentation = pages.map((page) => page.text).join("\n");
const api = JSON.parse(readFileSync(join(project, "openapi/v1.json"), "utf8"));

// Names and labels in the pages must exist in the code.
for (const { name, text } of pages) {
  const prose = text.replace(/```[\s\S]*?```/g, "");
  for (const value of matches(prose, /`([^`\n]+)`/g)) {
    const isError = /^[A-Za-z]+:[-A-Z0-9_]+$/.test(value);
    const isName =
      /^[A-Z][A-Z0-9]*(_[A-Z0-9]+)+$/.test(value) ||
      /^(plan|recording)\.[a-z_]+$/.test(value) ||
      (/^[A-Za-z][A-Za-z0-9]+$/.test(value) && /[a-z][A-Z]/.test(value));
    if ((!isError && !isName) || value.startsWith("ASPNETCORE_")) continue;
    const isKnown =
      lowerCode.includes(value.toLowerCase()) ||
      (isError && value.split(":").every((part) => code.includes(part)));
    if (!isKnown) problems.push(`${name}: \`${value}\` is not in the code`);
  }
  if (!name.startsWith("dashboard/")) continue;
  for (const label of matches(prose, /\*\*([^*\n]+)\*\*/g)) {
    if (label.endsWith(".") || emphasis.has(label)) continue;
    const isKnown = label
      .split(" > ")
      .every((part) => lowerCode.includes(part.toLowerCase()));
    if (!isKnown)
      problems.push(`${name}: the label "${label}" is not in the dashboard`);
  }
}

// Endpoints of the public API.
const endpoints = csharpFiles
  .filter((path) => /[\\/]ApiV1\w+Controller\.cs$/.test(path))
  .flatMap((path) => {
    const text = readFileSync(path, "utf8");
    const route = text.match(/\[Route\("([^"]+)"\)\]/)?.[1];
    if (!route) return [];
    return [
      ...text.matchAll(
        /\[Http(Get|Post|Put|Patch|Delete)(?:\("([^"]*)"\))?\]/g,
      ),
    ].map(
      ([, method, path]) =>
        `${method.toLowerCase()} /${route}${path ? `/${path}` : ""}`,
    );
  });
const documentedEndpoints = Object.entries(api.paths).flatMap(([path, item]) =>
  Object.keys(item).map((method) => `${method} ${path}`),
);
for (const endpoint of endpoints)
  if (!documentedEndpoints.includes(endpoint))
    problems.push(`openapi/v1.json does not have ${endpoint}`);
for (const endpoint of documentedEndpoints)
  if (!endpoints.includes(endpoint))
    problems.push(`openapi/v1.json has ${endpoint}, but the code does not`);

// Fields and values of the public API and the webhooks.
function membersOf(name) {
  const match = csharp.match(
    new RegExp(`class ${name}\\b[^{]*\\{([\\s\\S]*?)\\r?\\n {4}\\}`),
  );
  if (!match) problems.push(`the code has no class ${name}`);
  return matches(match?.[1] ?? "", /public [\w<>?[\],. ]+? (\w+) \{ get;/g);
}

function compare(what, real, documented) {
  for (const item of real)
    if (!documented.includes(item)) problems.push(`${what} lacks ${item}`);
  for (const item of documented)
    if (!real.includes(item))
      problems.push(`${what} has ${item}, but the code does not`);
}

const schemas = {
  Call: "CallResponseModel",
  Message: "MessageResponseModel",
  PhoneNumber: "PhoneNumberResponseModel",
  SendMessageRequest: "MessageSendModel",
  PlanState: "PlanStateModel",
  PlanServiceState: "PlanServiceStateModel",
  PlanBundleState: "PlanBundleStateModel",
  PlanSyncState: "PlanSyncStateModel",
  PlanRefusal: "PlanRefusalModel",
};
for (const [schema, name] of Object.entries(schemas))
  compare(
    `the schema ${schema}`,
    membersOf(name).map(lowerFirst),
    Object.keys(api.components.schemas[schema].properties),
  );

const recording = api.components.schemas.NumberRecording.properties;
compare(
  "the schema NumberRecording",
  membersOf("PhoneNumberRecordingData").map(lowerFirst),
  Object.keys(recording),
);
compare(
  "the announcement in NumberRecording",
  membersOf("RecordingAnnouncementData").map(lowerFirst),
  Object.keys(recording.announcement.properties),
);
compare(
  "the schema Recording",
  [...membersOf("CallRecordingModel"), ...membersOf("RecordingModel")].map(
    lowerFirst,
  ),
  Object.keys(api.components.schemas.Recording.properties),
);

for (const name of ["CallStatus", "MessageStatus"]) {
  const body =
    csharp.match(new RegExp(`enum ${name}Enum\\s*\\{([\\s\\S]*?)\\}`))?.[1] ??
    "";
  const values = body
    .replace(/\/\/.*$/gm, "")
    .split(",")
    .map((item) => item.split("=")[0].trim())
    .filter(Boolean);
  compare(`the schema ${name}`, values, api.components.schemas[name].enum);
}

const webhooks = pages.find((page) => page.name === "build/webhooks.mdx").text;
for (const name of [
  "WebhookStatusPayload",
  "MessageWebhookPayload",
  "PlanWebhookPayload",
])
  for (const field of membersOf(name))
    if (!webhooks.includes(`\`${field}\``))
      problems.push(`build/webhooks.mdx lacks ${field} of ${name}`);

const planEvents = csharpFiles.filter((path) => path.endsWith("PlanEvents.cs"));
const events = [
  ...matches(read(planEvents), /"(plan\.[a-z_]+)"/g),
  ...matches(csharp, /Notify\("([a-z]+\.[a-z_]+)"/g),
];
for (const event of events)
  if (!webhooks.includes(`\`${event}\``))
    problems.push(`build/webhooks.mdx lacks the event ${event}`);

// Configuration keys.
for (const [section, value] of Object.entries(
  JSON.parse(readFileSync(settingsFile, "utf8").replace(/^\uFEFF/, "")),
)) {
  if (value === null || typeof value !== "object") continue;
  for (const key of Object.keys(value))
    if (!documentation.includes(`${section}:${key}`))
      problems.push(`no page explains the setting ${section}:${key}`);
}

// Titles, tabs and fields of the dashboard. Some of them need no text of their
// own, so they are only listed and somebody has to look at them.
const lowerPages = documentation.toLowerCase();
const labels = matches(
  read(viewFiles),
  /<(?:h[1-3]|label|a class="nav-link")[^>]*>\s*([^<@]+?)\s*</g,
)
  .map((label) => label.replaceAll("&amp;", "&"))
  .filter((label) => !lowerPages.includes(label.toLowerCase()));

console.log(
  `Compared ${pages.length} pages with ${csharpFiles.length} code files: ${endpoints.length} endpoints and ${new Set(events).size} events.`,
);
if (labels.length)
  console.log(
    `Dashboard texts that no page uses, please look at them:\n  ${labels.join("\n  ")}`,
  );
const open = [...new Set(problems)].filter((problem) => !waiting.has(problem));
for (const problem of waiting)
  if (problems.includes(problem)) console.log(`Waiting: ${problem}`);
if (open.length) {
  console.error(open.join("\n"));
  process.exitCode = 1;
} else {
  console.log("No differences found.");
}
