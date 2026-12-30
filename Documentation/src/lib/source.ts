import { docs } from "fumadocs-mdx:collections/server";
import type * as PageTree from "fumadocs-core/page-tree";
import { type InferPageType, loader, multiple } from "fumadocs-core/source";
import { lucideIconsPlugin } from "fumadocs-core/source/lucide-icons";
import { openapiPlugin, openapiSource } from "fumadocs-openapi/server";
import { i18n } from "@/lib/i18n";
import { openapi } from "./openapi";
import { siteUrl } from "./site";

type JsonObject = Record<string, unknown>;

export const source = loader(
  multiple({
    docs: docs.toFumadocsSource(),
    openapi: await openapiSource(openapi, {
      per: "custom",
      baseDir: "api-reference/v1",
      toPages(builder) {
        for (const item of builder.extract().operations) {
          const extracted = builder.fromExtractedOperation(item);
          if (!extracted) continue;

          const { operation, displayName } = extracted;
          const group = operation.tags?.[0]?.toLowerCase().replaceAll(" ", "-");
          if (!group || !operation.operationId) {
            throw new Error(
              `${item.method} ${item.path} needs a tag and an operationId`,
            );
          }

          builder.create({
            path: `${group}/${operation.operationId}.mdx`,
            schemaId: builder.id,
            info: { title: displayName, description: operation.description },
            type: "operation",
            item,
          });
        }
      },
    }),
  }),
  {
    baseUrl: "/",
    i18n,
    plugins: [lucideIconsPlugin(), openapiPlugin()],
  },
);

export function getPageTree(locale: string): PageTree.Root {
  return source.pageTree[locale] || Object.values(source.pageTree)[0];
}

export function getOrderedPages(locale: string) {
  const pages = new Map(source.getPages(locale).map((p) => [p.url, p]));
  const ordered = new Set<InferPageType<typeof source>>();

  function visit(node: PageTree.Node) {
    if (node.type === "page") {
      const page = pages.get(node.url);
      if (page) ordered.add(page);
    }
    if (node.type === "folder") {
      const index = node.index && pages.get(node.index.url);
      if (index) ordered.add(index);
      node.children.forEach(visit);
    }
  }

  getPageTree(locale).children.forEach(visit);
  return [...ordered];
}

export async function getLLMText(page: InferPageType<typeof source>) {
  const reference = `(Reference: ${siteUrl}${page.url})`;

  if (page.data.type === "openapi") {
    const { bundled } = await page.data.getSchema();
    const operation = page.data.getAPIPageProps().operations?.[0];
    if (!operation) return `# ${page.data.title} ${reference}`;

    const { path, method } = operation;
    const pathItem = (bundled.paths?.[path] ?? {}) as JsonObject;
    const spec = pathItem[method.toLowerCase()];
    const document = {
      path,
      method: method.toUpperCase(),
      operation: spec,
      components: collectComponents(spec, bundled as unknown as JsonObject),
    };

    return `# ${page.data.title} [${document.method} ${path}] ${reference}\n\n\`\`\`json\n${JSON.stringify(document, null, 2)}\n\`\`\``;
  }

  const text = await page.data.getText("processed");
  return `# ${page.data.title} ${reference}\n\n${text.trim()}`;
}

function collectComponents(
  value: unknown,
  root: JsonObject,
  found: JsonObject = {},
): JsonObject {
  if (!value || typeof value !== "object") return found;

  for (const [key, child] of Object.entries(value)) {
    if (key === "$ref" && typeof child === "string") {
      if (found[child] || !child.startsWith("#/")) continue;
      const target = child
        .slice(2)
        .split("/")
        .reduce<unknown>((node, part) => (node as JsonObject)?.[part], root);
      found[child] = target;
      collectComponents(target, root, found);
    } else {
      collectComponents(child, root, found);
    }
  }
  return found;
}
