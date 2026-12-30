import { i18n } from "@/lib/i18n";
import { getLLMText, getOrderedPages } from "@/lib/source";

export const revalidate = false;

export async function GET() {
  const pages = getOrderedPages(i18n.defaultLanguage);
  const texts = await Promise.all(pages.map(getLLMText));
  return new Response(texts.join("\n\n"));
}
