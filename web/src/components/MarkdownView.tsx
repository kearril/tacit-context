import { isValidElement, useMemo, type ReactNode } from "react";
import Markdown, { defaultUrlTransform } from "react-markdown";
import { Link } from "react-router";
import remarkGfm from "remark-gfm";
import { CopyButton } from "@/components/CopyButton";
import { ScrollArea } from "@/components/ui/scroll-area";
import { copy } from "@/copy";
import { rewriteWikilinks, WIKILINK_SCHEME } from "@/lib/format";
import { pagePath } from "@/lib/routes";
import { cn } from "@/lib/utils";

function safeDecodeSlug(raw: string): string | null {
  try {
    const decoded = decodeURIComponent(raw);
    return /^[a-z0-9][a-z0-9-]*$/.test(decoded) ? decoded : null;
  } catch {
    return null;
  }
}

function extractText(node: ReactNode): string {
  if (typeof node === "string" || typeof node === "number") {
    return String(node);
  }
  if (Array.isArray(node)) {
    return node.map(extractText).join("");
  }
  if (isValidElement<{ readonly children?: ReactNode }>(node)) {
    return extractText(node.props.children);
  }
  return "";
}

function MarkdownCodeBlock({ children }: { readonly children?: ReactNode }) {
  let language: string | null = null;
  if (isValidElement<{ readonly className?: string }>(children)) {
    const match = /language-([^\s]+)/.exec(children.props.className ?? "");
    if (match?.[1]) {
      language = match[1];
    }
  }
  const codeText = extractText(children).replace(/\n$/, "");

  return (
    <div className="prose-code-block group my-3.5 max-w-full min-w-0 overflow-hidden rounded-2xl border border-border/60 bg-surface/55">
      <div className="flex items-center justify-between gap-2 border-b border-border/45 px-3.5 py-1.5">
        <span className="font-mono text-[11px] font-medium tracking-wide text-muted-foreground/85 lowercase select-none">
          {language ?? ""}
        </span>
        <CopyButton
          value={codeText}
          label={copy.common.copyCode}
          size="icon-xs"
          variant="ghost"
          className="size-6 rounded-lg text-muted-foreground/80 opacity-80 transition-opacity group-hover:opacity-100 hover:bg-muted/70 hover:text-foreground focus-visible:opacity-100"
        />
      </div>
      <ScrollArea orientation="horizontal">
        <pre className="px-4 py-3 text-[13px] leading-relaxed">{children}</pre>
      </ScrollArea>
    </div>
  );
}

export function MarkdownView({ markdown, className }: { readonly markdown: string; readonly className?: string }) {
  const prepared = useMemo(() => rewriteWikilinks(markdown), [markdown]);
  return (
    <div className={cn("prose-tacit min-w-0", className)}>
      <Markdown
        remarkPlugins={[remarkGfm]}
        urlTransform={(url) => (url.startsWith(WIKILINK_SCHEME) ? url : defaultUrlTransform(url))}
        components={{
          a({ href, children }) {
            if (href?.startsWith(WIKILINK_SCHEME)) {
              const slug = safeDecodeSlug(href.slice(WIKILINK_SCHEME.length));
              if (slug) {
                return (
                  <Link
                    to={pagePath(slug)}
                    className="font-medium text-primary underline decoration-primary/40 underline-offset-3 hover:decoration-primary"
                  >
                    {children}
                  </Link>
                );
              }
              return <span>{children}</span>;
            }
            if (!href) {
              return <span>{children}</span>;
            }
            return (
              <a href={href} target="_blank" rel="noreferrer">
                {children}
              </a>
            );
          },
          pre({ children }) {
            return <MarkdownCodeBlock>{children}</MarkdownCodeBlock>;
          },
          table({ children }) {
            return (
              <ScrollArea
                orientation="horizontal"
                viewportTabIndex={0}
                viewportRole="region"
                viewportAriaLabel={copy.common.tableRegion}
                className="prose-table-wrap my-3.5 rounded-xl border border-border/55"
              >
                <table>{children}</table>
              </ScrollArea>
            );
          },
        }}
      >
        {prepared}
      </Markdown>
    </div>
  );
}
