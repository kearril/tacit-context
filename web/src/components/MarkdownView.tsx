import { useMemo } from "react";
import Markdown from "react-markdown";
import { Link } from "react-router";
import remarkGfm from "remark-gfm";
import { rewriteWikilinks, WIKILINK_SCHEME } from "@/lib/format";
import { pagePath } from "@/lib/routes";
import { cn } from "@/lib/utils";

export function MarkdownView({ markdown, className }: { readonly markdown: string; readonly className?: string }) {
  const prepared = useMemo(() => rewriteWikilinks(markdown), [markdown]);
  return (
    <div className={cn("prose-tacit", className)}>
      <Markdown
        remarkPlugins={[remarkGfm]}
        urlTransform={(url) => (url.startsWith(WIKILINK_SCHEME) ? url : url)}
        components={{
          a({ href, children }) {
            if (href?.startsWith(WIKILINK_SCHEME)) {
              const slug = decodeURIComponent(href.slice(WIKILINK_SCHEME.length));
              return (
                <Link
                  to={pagePath(slug)}
                  className="font-medium text-primary underline decoration-primary/40 underline-offset-3 hover:decoration-primary"
                >
                  {children}
                </Link>
              );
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
