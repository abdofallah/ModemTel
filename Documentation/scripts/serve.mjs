import { createReadStream, statSync } from "node:fs";
import { createServer } from "node:http";
import { dirname, extname, join, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";

// Shows the built site on this computer only: node scripts/serve.mjs 5000
const out = resolve(dirname(fileURLToPath(import.meta.url)), "../out");
const port = Number(process.argv[2] ?? 5000);
const types = {
  ".css": "text/css; charset=utf-8",
  ".html": "text/html; charset=utf-8",
  ".ico": "image/x-icon",
  ".js": "text/javascript; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".md": "text/plain; charset=utf-8",
  ".png": "image/png",
  ".svg": "image/svg+xml",
  ".txt": "text/plain; charset=utf-8",
  ".woff2": "font/woff2",
};

function find(path) {
  return statSync(path, { throwIfNoEntry: false });
}

function send(response, status, file) {
  response.writeHead(status, {
    "Content-Type": types[extname(file)] ?? "application/octet-stream",
  });
  createReadStream(file).pipe(response);
}

if (!find(join(out, "index.html")))
  throw new Error("There is no built site. Run pnpm build first.");

createServer((request, response) => {
  let path;
  try {
    path = decodeURIComponent(request.url.split("?")[0]);
  } catch {
    path = "";
  }

  const file = join(out, path);
  const isInside = file === `${out}${sep}` || file.startsWith(`${out}${sep}`);
  if (!path.startsWith("/") || path.includes("\0") || !isInside) {
    send(response, 404, join(out, "404.html"));
    return;
  }

  const entry = find(file);
  if (entry?.isDirectory() && !path.endsWith("/")) {
    response.writeHead(301, { Location: `${encodeURI(path)}/` });
    response.end();
    return;
  }

  const target = entry?.isDirectory() ? join(file, "index.html") : file;
  if (find(target)?.isFile()) send(response, 200, target);
  else send(response, 404, join(out, "404.html"));
}).listen(port, "localhost", () => {
  console.log(`The site is on http://localhost:${port}`);
});
