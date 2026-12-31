import { notFound } from "next/navigation";
import { getLLMText, source } from "@/lib/source";

export const revalidate = false;

export async function GET(
  _req: Request,
  props: { params: Promise<{ lang: string; slug?: string[] }> },
) {
  const { lang, slug } = await props.params;
  const page = source.getPage(
    slug?.join("/").replace(/\.md$/, "").split("/"),
    lang,
  );
  if (!page) notFound();

  return new Response(await getLLMText(page), {
    headers: { "Content-Type": "text/plain; charset=utf-8" },
  });
}

export function generateStaticParams() {
  return source.generateParams().map(({ lang, slug }) => ({
    lang,
    slug: `${slug.join("/")}.md`.split("/"),
  }));
}
