import type { ReactNode } from "react";
import { DocsLayout } from "@/components/layout/notebook";
import { rightToLeftLanguages } from "@/lib/i18n";
import { baseOptions } from "@/lib/layout.shared";
import { getPageTree } from "@/lib/source";

export default async function Layout({
  params,
  children,
}: {
  children: ReactNode;
  params: Promise<{ lang: string }>;
}) {
  const { lang } = await params;
  const { nav, ...base } = baseOptions(lang);

  return (
    <DocsLayout
      {...base}
      nav={{ ...nav, mode: "top" }}
      tabMode="navbar"
      tree={getPageTree(lang)}
      dir={rightToLeftLanguages.includes(lang) ? "rtl" : "ltr"}
    >
      {children}
    </DocsLayout>
  );
}
