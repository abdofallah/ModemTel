import { defineI18nUI } from "fumadocs-ui/i18n";
import type { ReactNode } from "react";
import { Provider } from "@/components/provider";
import { availableLanguages, i18n, rightToLeftLanguages } from "@/lib/i18n";

const { provider } = defineI18nUI(i18n, {
  translations: {
    en: { displayName: "English" },
  },
});

export default async function LanguageLayout({
  params,
  children,
}: {
  params: Promise<{ lang: string }>;
  children: ReactNode;
}) {
  const { lang } = await params;

  return (
    <Provider
      dir={rightToLeftLanguages.includes(lang) ? "rtl" : "ltr"}
      i18n={provider(lang)}
    >
      {children}
    </Provider>
  );
}

export function generateStaticParams() {
  return availableLanguages.map((lang) => ({ lang }));
}
