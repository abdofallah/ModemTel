import { createMDX } from "fumadocs-mdx/next";
import { PHASE_PRODUCTION_BUILD } from "next/constants.js";

const withMDX = createMDX();

/** @type {import('next').NextConfig} */
const shared = {
  reactStrictMode: true,
  images: { unoptimized: true },
};

// "pnpm build" writes static files. scripts/finish-export.mjs then gives them
// the same addresses that the rules below give to the pages in "pnpm dev".
/** @type {import('next').NextConfig} */
const build = {
  ...shared,
  output: "export",
  trailingSlash: true,
};

/** @type {import('next').NextConfig} */
const development = {
  ...shared,
  async redirects() {
    return [{ source: "/", destination: "/intro", permanent: false }];
  },
  async rewrites() {
    return [
      {
        source: "/:lang/:path*.md",
        destination: "/llms.md/docs/:lang/:path*.md",
      },
      // Add new languages here, next to "en".
      {
        source: "/:path((?!en$|en/|_next/|docs-api/|llms).+)",
        destination: "/en/:path",
      },
    ];
  },
};

export default (phase) =>
  withMDX(phase === PHASE_PRODUCTION_BUILD ? build : development);
