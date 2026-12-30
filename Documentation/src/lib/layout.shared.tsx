import type { BaseLayoutProps } from "fumadocs-ui/layouts/shared";
import Image from "next/image";
import { availableLanguages, i18n } from "@/lib/i18n";

export function baseOptions(_locale: string): BaseLayoutProps {
  return {
    i18n: availableLanguages.length > 1 ? i18n : false,
    githubUrl: "https://github.com/abdofallah/ModemTel",
    nav: {
      title: (
        <>
          <Image
            src="/logo-on-light.svg"
            alt="ModemTel"
            width={132}
            height={22}
            priority
            className="block dark:hidden"
          />
          <Image
            src="/logo-on-dark.svg"
            alt="ModemTel"
            width={132}
            height={22}
            priority
            className="hidden dark:block"
          />
        </>
      ),
      transparentMode: "top",
    },
  };
}
