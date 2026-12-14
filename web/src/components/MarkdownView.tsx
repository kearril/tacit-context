import { useMemo } from "react";
import Markdown, { defaultUrlTransform } from "react-markdown";
import { Link } from "react-router";
import remarkGfm from "remark-gfm";
import { rewriteWikilinks, WIKILINK_SCHEME } from "@/lib/format";
import { pagePath } from "@/lib/routes";
import { cn } from "@/lib/utils";

function safeDecodeSlug(raw: string): string | null {
  try {
    const decoded = decodeURIComponent(raw);
    return /^[a-z0-9-]+$/i.test(decoded) ? decoded : null;
  } catch {
    return null;
  }
}

export function MarkdownView({ markdown, className }: { readonly markdown: string; readonly className?: string }) {
  const prepared = useMemo(() => rewriteWikilinks(markdown), [markdown]);
  return (
    <div className={cn("prose-tacit", className)}>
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
        }}
      >
        {prepared}
      </Markdown>
    </div>
  );
}
