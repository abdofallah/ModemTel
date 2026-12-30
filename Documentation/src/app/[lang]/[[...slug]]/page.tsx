import type { Metadata } from "next";
import { notFound, redirect } from "next/navigation";
import { PageActions } from "@/components/ai/page-actions";
import { APIPage } from "@/components/api/api-page";
import {
  DocsBody,
  DocsDescription,
  DocsPage,
  DocsTitle,
} from "@/components/layout/notebook/page";
import { i18n, rightToLeftLanguages } from "@/lib/i18n";
import { source } from "@/lib/source";
import { getMDXComponents } from "@/mdx-components";

type PageParams = Promise<{ lang: string; slug?: string[] }>;

export default async function Page(props: { params: PageParams }) {
  const { lang, slug } = await props.params;
  if (!slug) {
    redirect(lang === i18n.defaultLanguage ? "/intro" : `/${lang}/intro`);
  }

  const page = source.getPage(slug, lang);
  if (!page) notFound();

  const dir = rightToLeftLanguages.includes(lang) ? "rtl" : "ltr";
  const markdownUrl = `/${lang}/${slug.join("/")}.md`;

  if (page.data.type === "openapi") {
    return (
      <DocsPage full>
        <DocsTitle dir={dir}>{page.data.title}</DocsTitle>
        <PageActions markdownUrl={markdownUrl} />
        <DocsBody dir={dir}>
          <APIPage {...page.data.getAPIPageProps()} />
        </DocsBody>
      </DocsPage>
    );
  }

  const MDX = page.data.body;

  return (
    <DocsPage toc={page.data.toc} full={page.data.full}>
      <DocsTitle dir={dir}>{page.data.title}</DocsTitle>
      <DocsDescription className="mb-0" dir={dir}>
        {page.data.description}
      </DocsDescription>
      <PageActions markdownUrl={markdownUrl} />
      <DocsBody dir={dir}>
        <MDX components={getMDXComponents()} />
      </DocsBody>
    </DocsPage>
  );
}

export function generateStaticParams() {
  return source.generateParams();
}

export async function generateMetadata(props: {
  params: PageParams;
}): Promise<Metadata> {
  const { lang, slug } = await props.params;
  if (!slug) return {};

  const page = source.getPage(slug, lang);
  if (!page) notFound();

  return { title: page.data.title, description: page.data.description };
}
