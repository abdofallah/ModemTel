import { createFromSource } from "fumadocs-core/search/server";
import { searchLanguages } from "@/lib/i18n";
import { source } from "@/lib/source";

export const revalidate = false;

export const { staticGET: GET } = createFromSource(source, {
  localeMap: searchLanguages,
});
