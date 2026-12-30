"use client";

import { FrameworkProvider } from "fumadocs-core/framework";
import { RootProvider } from "fumadocs-ui/provider/base";
import Image from "next/image";
import Link from "next/link";
import { useParams, usePathname, useRouter } from "next/navigation";
import type { ComponentProps } from "react";
import SearchDialog from "@/components/search";
import { i18n } from "@/lib/i18n";

const defaultPrefix = `/${i18n.defaultLanguage}`;

function usePublicPathname() {
  const pathname = usePathname();
  if (pathname === defaultPrefix) return "/";
  return pathname.startsWith(`${defaultPrefix}/`)
    ? pathname.slice(defaultPrefix.length)
    : pathname;
}

export function Provider(
  props: Omit<ComponentProps<typeof RootProvider>, "search">,
) {
  return (
    <FrameworkProvider
      usePathname={usePublicPathname}
      useRouter={useRouter}
      useParams={useParams as () => Record<string, string | string[]>}
      Link={Link as ComponentProps<typeof FrameworkProvider>["Link"]}
      Image={Image as ComponentProps<typeof FrameworkProvider>["Image"]}
    >
      <RootProvider {...props} search={{ SearchDialog }} />
    </FrameworkProvider>
  );
}
