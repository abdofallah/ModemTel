"use client";

import { useTheme } from "next-themes";
import { useEffect, useId, useState } from "react";

export function Mermaid({ chart }: { chart: string }) {
  const id = useId().replace(/[^a-zA-Z0-9]/g, "");
  const { resolvedTheme } = useTheme();
  const [svg, setSvg] = useState("");
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let active = true;

    async function draw() {
      try {
        const { default: mermaid } = await import("mermaid");
        mermaid.initialize({
          startOnLoad: false,
          securityLevel: "strict",
          fontFamily: "inherit",
          theme: resolvedTheme === "dark" ? "dark" : "neutral",
        });
        const result = await mermaid.render(`diagram-${id}`, chart);
        if (active) setSvg(result.svg);
      } catch {
        if (active) setFailed(true);
      }
    }

    draw();
    return () => {
      active = false;
    };
  }, [chart, id, resolvedTheme]);

  if (failed) {
    return (
      <pre className="overflow-x-auto rounded-xl border bg-fd-card p-4 text-sm">
        {chart}
      </pre>
    );
  }

  return (
    <div
      className="not-prose my-6 min-h-64 overflow-x-auto rounded-xl border bg-fd-card p-4 [&_svg]:mx-auto [&_svg]:h-auto [&_svg]:min-w-[560px]"
      // biome-ignore lint/security/noDangerouslySetInnerHtml: Mermaid returns sanitised SVG in strict mode
      dangerouslySetInnerHTML={{ __html: svg }}
    />
  );
}
