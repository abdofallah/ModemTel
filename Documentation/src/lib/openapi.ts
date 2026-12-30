import { readFileSync } from "node:fs";
import { join } from "node:path";
import { createOpenAPI } from "fumadocs-openapi/server";

export const openapi = createOpenAPI({
  input() {
    const file = join(process.cwd(), "openapi", "v1.json");
    return { v1: JSON.parse(readFileSync(file, "utf-8")) };
  },
});
