import { ArrowUpRight } from "lucide-react";
import { isValidElement, useEffect, useMemo, useState, type ReactNode } from "react";
import Markdown, { defaultUrlTransform } from "react-markdown";
import { Link } from "react-router";
import remarkGfm from "remark-gfm";
import remarkMath from "remark-math";
import { CopyButton } from "@/components/CopyButton";
import { ScrollArea } from "@/components/ui/scroll-area";
import { copy } from "@/copy";
import { extractMarkdownHeadings, rewriteWikilinks, WIKILINK_SCHEME } from "@/lib/markdown";
import { getLoadedKatex, isLikelyInlineMath, loadKatex, renderMathHtml } from "@/lib/math";
import { pagePath } from "@/lib/routes";
import { cn } from "@/lib/utils";

type HighlightModule = typeof import("@/lib/highlight");

let cachedHighlighter: HighlightModule | null = null;
let highlighterPromise: Promise<HighlightModule> | null = null;

function loadHighlighter(): Promise<HighlightModule> {
  if (cachedHighlighter) {
    return Promise.resolve(cachedHighlighter);
  }
  if (!highlighterPromise) {
    highlighterPromise = import("@/lib/highlight")
      .then((mod) => {
        cachedHighlighter = mod;
        return mod;
      })
      .catch((err) => {
        highlighterPromise = null;
        throw err;
      });
  }
  return highlighterPromise;
}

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

function hasClassName(className: string | undefined, target: string): boolean {
  if (!className) {
    return false;
  }
  return className.split(/\s+/).includes(target);
}

function MathContent({ expression, displayMode }: { readonly expression: string; readonly displayMode: boolean }) {
  const [katex, setKatex] = useState(() => getLoadedKatex());

  useEffect(() => {
    if (katex) {
      return;
    }
    let cancelled = false;
    void loadKatex()
      .then((loaded) => {
        if (!cancelled) {
          setKatex(() => loaded);
        }
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [katex]);

  const html = useMemo(
    () => (katex ? renderMathHtml(katex, expression, displayMode) : null),
    [katex, expression, displayMode],
  );

  if (!html) {
    return displayMode ? (
      <div className="prose-math-display font-mono text-[13px] text-muted-foreground">{expression}</div>
    ) : (
      <span className="font-mono text-[0.86em] text-foreground/90">{expression}</span>
    );
  }

  if (displayMode) {
    return (
      <div
        className="prose-math-display"
        // KaTeX output is generated locally with trust: false and throwOnError: false.
        dangerouslySetInnerHTML={{ __html: html }}
      />
    );
  }

  return (
    <span
      className="prose-math-inline"
      // KaTeX output is generated locally with trust: false and throwOnError: false.
      dangerouslySetInnerHTML={{ __html: html }}
    />
  );
}

function MarkdownCodeBlock({ children }: { readonly children?: ReactNode }) {
  let language: string | null = null;
  let isDisplayMath = false;
  if (isValidElement<{ readonly className?: string }>(children)) {
    const className = children.props.className ?? "";
    isDisplayMath = hasClassName(className, "math-display");
    const match = /language-([^\s]+)/.exec(className);
    if (match?.[1] && match[1] !== "math") {
      language = match[1];
    }
  }
  const codeText = extractText(children).replace(/\n$/, "");

  const [highlighter, setHighlighter] = useState<HighlightModule | null>(() => cachedHighlighter);

  useEffect(() => {
    if (isDisplayMath || !language || highlighter) {
      return;
    }
    let cancelled = false;
    void loadHighlighter()
      .then((mod) => {
        if (!cancelled) {
          setHighlighter(() => mod);
        }
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [isDisplayMath, language, highlighter]);

  const highlightedHtml = useMemo(
    () => (language && highlighter ? highlighter.highlightCode(codeText, language) : null),
    [codeText, language, highlighter],
  );

  if (isDisplayMath) {
    return <MathContent expression={codeText} displayMode />;
  }

  return (
    <div className="prose-code-block group relative my-3.5 max-w-full min-w-0 overflow-hidden rounded-2xl border border-border/60 bg-surface/55">
      {language ? (
        <div className="flex items-center justify-between gap-2 border-b border-border/45 px-3.5 py-1.5">
          <span className="font-mono text-[11px] font-medium tracking-wide text-muted-foreground/85 lowercase select-none">
            {language}
          </span>
          <CopyButton
            value={codeText}
            label={copy.common.copyCode}
            size="icon-xs"
            variant="ghost"
            className="size-6 rounded-lg text-muted-foreground/80 opacity-80 transition-opacity group-hover:opacity-100 hover:bg-muted/70 hover:text-foreground focus-visible:opacity-100"
          />
        </div>
      ) : (
        <div className="absolute top-2 right-2 z-10">
          <CopyButton
            value={codeText}
            label={copy.common.copyCode}
            size="icon-xs"
            variant="ghost"
            className="size-6 rounded-lg bg-surface/85 text-muted-foreground/80 opacity-75 backdrop-blur-xs transition-opacity group-hover:opacity-100 hover:bg-muted/80 hover:text-foreground focus-visible:opacity-100"
          />
        </div>
      )}
      <ScrollArea orientation="horizontal">
        <pre className={cn("px-4 py-3 text-[13px] leading-relaxed", !language && "pr-11")}>
          {highlightedHtml ? (
            <code
              className={`hljs language-${language}`}
              // Highlighted spans come strictly from highlight.js escaping raw code text.
              dangerouslySetInnerHTML={{ __html: highlightedHtml }}
            />
          ) : (
            children
          )}
        </pre>
      </ScrollArea>
    </div>
  );
}

export function MarkdownView({
  markdown,
  className,
  headingIdPrefix,
  compactHeadings = false,
}: {
  readonly markdown: string;
  readonly className?: string;
  readonly headingIdPrefix?: string;
  readonly compactHeadings?: boolean;
}) {
  const prepared = useMemo(() => rewriteWikilinks(markdown), [markdown]);
  const headingIndexByLine = useMemo(() => {
    if (!headingIdPrefix) {
      return null;
    }
    const map = new Map<number, number>();
    for (const heading of extractMarkdownHeadings(prepared)) {
      map.set(heading.line, heading.index);
    }
    return map;
  }, [prepared, headingIdPrefix]);

  function resolveHeadingId(node: { position?: { start?: { line?: number } } } | undefined): string | undefined {
    if (!headingIdPrefix || !headingIndexByLine) {
      return undefined;
    }
    const line = node?.position?.start?.line;
    if (line === undefined) {
      return undefined;
    }
    const idx = headingIndexByLine.get(line);
    return idx !== undefined ? `${headingIdPrefix}-${idx}` : undefined;
  }

  return (
    <div className={cn("prose-tacit min-w-0", compactHeadings && "prose-tacit-compact", className)}>
      <Markdown
        remarkPlugins={[remarkGfm, remarkMath]}
        urlTransform={(url) => (url.startsWith(WIKILINK_SCHEME) ? url : defaultUrlTransform(url))}
        components={{
          h2({ node, children }) {
            return (
              <h2 id={resolveHeadingId(node)} className={headingIdPrefix ? "scroll-mt-5" : undefined}>
                {children}
              </h2>
            );
          },
          h3({ node, children }) {
            return (
              <h3 id={resolveHeadingId(node)} className={headingIdPrefix ? "scroll-mt-5" : undefined}>
                {children}
              </h3>
            );
          },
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
            const isExternal = /^https?:\/\//i.test(href);
            return (
              <a href={href} target="_blank" rel="noreferrer">
                {children}
                {isExternal && (
                  <ArrowUpRight
                    className="ml-0.5 inline-block size-3 shrink-0 align-[-0.1em] opacity-60"
                    aria-hidden="true"
                  />
                )}
              </a>
            );
          },
          code({ className: codeClassName, children }) {
            if (hasClassName(codeClassName, "math-inline")) {
              const expression = extractText(children);
              if (!isLikelyInlineMath(expression)) {
                return <>${expression}$</>;
              }
              return <MathContent expression={expression} displayMode={false} />;
            }
            return <code className={codeClassName}>{children}</code>;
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
