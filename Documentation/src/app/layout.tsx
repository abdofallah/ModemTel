import type { Metadata } from "next";
import { Inter, JetBrains_Mono } from "next/font/google";
import type { ReactNode } from "react";
import { i18n, rightToLeftLanguages } from "@/lib/i18n";
import { siteDescription, siteName, siteUrl } from "@/lib/site";
import "./global.css";

const inter = Inter({ subsets: ["latin"], variable: "--font-inter" });
const jetBrainsMono = JetBrains_Mono({
  subsets: ["latin"],
  variable: "--font-jetbrains-mono",
});

export const metadata: Metadata = {
  metadataBase: new URL(siteUrl),
  title: { template: `%s | ${siteName}`, default: siteName },
  description: siteDescription,
  icons: {
    icon: [
      { url: "/favicon.ico", sizes: "48x48" },
      { url: "/favicon.svg", type: "image/svg+xml" },
    ],
    apple: "/apple-touch-icon.png",
  },
  openGraph: { type: "website", siteName },
};

export default async function Layout({
  params,
  children,
}: {
  params: Promise<{ lang?: string }>;
  children: ReactNode;
}) {
  const { lang = i18n.defaultLanguage } = await params;

  return (
    <html
      lang={lang}
      className={`${inter.variable} ${jetBrainsMono.variable}`}
      suppressHydrationWarning
    >
      <body
        className="flex min-h-screen flex-col font-sans"
        dir={rightToLeftLanguages.includes(lang) ? "rtl" : "ltr"}
      >
        {children}
      </body>
    </html>
  );
}
