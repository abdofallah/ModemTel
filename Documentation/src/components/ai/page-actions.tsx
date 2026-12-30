"use client";

import {
  Bot,
  Check,
  ChevronDown,
  Copy,
  ExternalLink,
  FileText,
  MessageSquare,
} from "lucide-react";
import { useState } from "react";
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover";
import { siteUrl } from "@/lib/site";

const actionClass =
  "inline-flex items-center gap-1.5 text-sm font-medium text-fd-muted-foreground transition-colors hover:text-fd-foreground";
const menuItemClass =
  "flex items-center gap-2 rounded-md px-2 py-1.5 text-sm hover:bg-fd-accent hover:text-fd-accent-foreground";

export function PageActions({ markdownUrl }: { markdownUrl: string }) {
  const [copyState, setCopyState] = useState<"idle" | "copied" | "failed">(
    "idle",
  );
  const prompt = encodeURIComponent(
    `Read ${siteUrl}${markdownUrl} so I can ask questions about it.`,
  );

  async function copyPage() {
    try {
      const response = await fetch(markdownUrl);
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      await navigator.clipboard.writeText(await response.text());
      setCopyState("copied");
    } catch {
      setCopyState("failed");
    }
    setTimeout(() => setCopyState("idle"), 2000);
  }

  return (
    <div className="mt-2 mb-4 flex flex-wrap items-center gap-x-5 gap-y-2 border-b pb-4">
      <button type="button" onClick={copyPage} className={actionClass}>
        {copyState === "copied" ? (
          <Check className="size-4" />
        ) : (
          <Copy className="size-4" />
        )}
        <span aria-live="polite">
          {copyState === "copied"
            ? "Copied"
            : copyState === "failed"
              ? "Could not copy"
              : "Copy page"}
        </span>
      </button>
      <a
        href={markdownUrl}
        target="_blank"
        rel="noreferrer"
        className={actionClass}
      >
        <FileText className="size-4" /> View as Markdown
      </a>
      <Popover>
        <PopoverTrigger className={actionClass}>
          More <ChevronDown className="size-4" />
        </PopoverTrigger>
        <PopoverContent align="start" className="flex w-56 flex-col p-1">
          <a
            href={`https://claude.ai/new?q=${prompt}`}
            target="_blank"
            rel="noreferrer"
            className={menuItemClass}
          >
            <MessageSquare className="size-4" /> Open in Claude
          </a>
          <a
            href={`https://chatgpt.com/?hint=search&q=${prompt}`}
            target="_blank"
            rel="noreferrer"
            className={menuItemClass}
          >
            <Bot className="size-4" /> Open in ChatGPT
          </a>
          <a
            href="/llms-full.txt"
            target="_blank"
            rel="noreferrer"
            className={menuItemClass}
          >
            <ExternalLink className="size-4" /> All pages as text
          </a>
        </PopoverContent>
      </Popover>
    </div>
  );
}
