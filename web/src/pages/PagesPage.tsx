import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { AlertTriangle, FileText, RotateCcw, Search, X } from "lucide-react";
import * as m from "motion/react-m";
import { useDeferredValue, useMemo, useRef, useState, type KeyboardEvent } from "react";
import { Link, useParams } from "react-router";
import { api, ApiError, call } from "@/api/client";
import { queryKeys, useGraph } from "@/api/queries";
import type { components } from "@/api/schema";
import { useDocumentTitle } from "@/app/use-document-title";
import { CopyButton } from "@/components/CopyButton";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { WorkstreamStatusIcon } from "@/components/StatusIndicator";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { copy } from "@/copy";
import { stripFrontMatter } from "@/lib/format";
import { NAV_PILL_SPRING, PANEL_SWAP } from "@/lib/motion";
import { pagePath, workstreamPath } from "@/lib/routes";
import { cn } from "@/lib/utils";

const t = copy.pages;

type GraphNode = components["schemas"]["GraphNode"];

const SORT_OPTIONS = ["updated", "title"] as const;
type SortBy = (typeof SORT_OPTIONS)[number];

const SORT_LABELS: Record<SortBy, string> = {
  updated: t.sortUpdated,
  title: t.sortTitle,
};

export function PagesPage() {
  const { slug } = useParams();
  const [filterText, setFilterText] = useState("");
  const deferredFilter = useDeferredValue(filterText);
  const [sortBy, setSortBy] = useState<SortBy>("updated");
  const searchInputRef = useRef<HTMLInputElement>(null);
  const sortRadioRefs = useRef<(HTMLButtonElement | null)[]>([]);

  const listQuery = useQuery({
    queryKey: queryKeys.pages,
    queryFn: () => call(api.GET("/api/pages")),
    staleTime: 15_000,
  });

  const graphQuery = useGraph();

  const allPages = useMemo(() => listQuery.data?.pages ?? [], [listQuery.data]);
  const hasFilter = filterText.trim().length > 0;

  const filtered = useMemo(() => {
    const needle = deferredFilter.trim().toLowerCase();
    const matched = needle
      ? allPages.filter(
          (p) =>
            p.title.toLowerCase().includes(needle) ||
            p.slug.toLowerCase().includes(needle) ||
            (p.summary ?? "").toLowerCase().includes(needle),
        )
      : [...allPages];

    if (sortBy === "title") {
      matched.sort((a, b) => (a.title || a.slug).localeCompare(b.title || b.slug, "zh-CN"));
    } else {
      matched.sort((a, b) => (b.updated ?? "").localeCompare(a.updated ?? "") || a.slug.localeCompare(b.slug));
    }
    return matched;
  }, [allPages, deferredFilter, sortBy]);

  const activeSlug = slug ?? filtered[0]?.slug ?? null;
  const activeMeta = useMemo(() => allPages.find((p) => p.slug === activeSlug) ?? null, [allPages, activeSlug]);

  useDocumentTitle(activeMeta?.title ? `${activeMeta.title} · ${t.title}` : t.title);

  const detailQuery = useQuery({
    queryKey: queryKeys.page(activeSlug ?? ""),
    queryFn: () => {
      if (!activeSlug) {
        return Promise.reject(new Error("Missing page slug"));
      }
      return call(api.GET("/api/pages/{slug}", { params: { path: { slug: activeSlug } } }));
    },
    enabled: activeSlug !== null,
    placeholderData: keepPreviousData,
    // Skip retry on 404 so missing wikilinks settle immediately instead of lingering on placeholder data.
    retry: (failureCount, error) => !(error instanceof ApiError && error.status === 404) && failureCount < 1,
    staleTime: 15_000,
  });

  const detailMeta = useMemo(
    () => allPages.find((p) => p.slug === detailQuery.data?.slug) ?? null,
    [allPages, detailQuery.data?.slug],
  );

  const parsed = useMemo(() => (detailQuery.data ? stripFrontMatter(detailQuery.data.text) : null), [detailQuery.data]);

  const related = useMemo(() => {
    const graph = graphQuery.data;
    const currentSlug = detailQuery.data?.slug ?? activeSlug;
    if (!graph || !currentSlug) {
      return { workstreams: [] as GraphNode[], pages: [] as GraphNode[] };
    }
    const selfId = `page:${currentSlug}`;
    const neighborIds = new Set<string>();
    for (const edge of graph.edges) {
      if (edge.source === selfId && edge.target !== selfId) {
        neighborIds.add(edge.target);
      } else if (edge.target === selfId && edge.source !== selfId) {
        neighborIds.add(edge.source);
      }
    }
    if (neighborIds.size === 0) {
      return { workstreams: [] as GraphNode[], pages: [] as GraphNode[] };
    }
    const workstreams: GraphNode[] = [];
    const pages: GraphNode[] = [];
    for (const node of graph.nodes) {
      if (!neighborIds.has(node.id)) {
        continue;
      }
      if (node.kind === "workstream") {
        workstreams.push(node);
      } else if (node.kind === "page") {
        pages.push(node);
      }
    }
    return { workstreams, pages };
  }, [graphQuery.data, detailQuery.data?.slug, activeSlug]);

  function handleSortRadioKeyDown(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    let nextIndex: number | null = null;
    if (event.key === "ArrowRight" || event.key === "ArrowDown") {
      nextIndex = (index + 1) % SORT_OPTIONS.length;
    } else if (event.key === "ArrowLeft" || event.key === "ArrowUp") {
      nextIndex = (index - 1 + SORT_OPTIONS.length) % SORT_OPTIONS.length;
    } else if (event.key === "Home") {
      nextIndex = 0;
    } else if (event.key === "End") {
      nextIndex = SORT_OPTIONS.length - 1;
    }
    if (nextIndex === null) {
      return;
    }
    event.preventDefault();
    const nextSort = SORT_OPTIONS[nextIndex];
    sortRadioRefs.current[nextIndex]?.focus();
    if (nextSort) {
      setSortBy(nextSort);
    }
  }

  function clearSearch() {
    setFilterText("");
    searchInputRef.current?.focus();
  }

  const header = (
    <div className="flex flex-col gap-2.5">
      <div className="relative">
        <Search
          className="pointer-events-none absolute top-1/2 left-3 size-3.5 -translate-y-1/2 text-muted-foreground"
          aria-hidden="true"
        />
        <input
          ref={searchInputRef}
          type="text"
          aria-label={t.filterPlaceholder}
          placeholder={t.filterPlaceholder}
          value={filterText}
          onChange={(e) => setFilterText(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Escape" && filterText) {
              e.preventDefault();
              setFilterText("");
            }
          }}
          className="h-8.5 w-full rounded-full border border-border/60 bg-surface/65 pr-8 pl-8.5 text-[13px] text-foreground transition-colors outline-none placeholder:text-muted-foreground/75 focus:border-primary/45 focus:bg-card focus-visible:ring-2 focus-visible:ring-ring/35"
        />
        {filterText && (
          <button
            type="button"
            aria-label={t.clearSearch}
            onClick={clearSearch}
            className="pressable absolute top-1/2 right-1.5 inline-flex size-6 -translate-y-1/2 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-muted/75 hover:text-foreground focus-visible:outline-2 focus-visible:outline-ring"
          >
            <X className="size-3.5" aria-hidden="true" />
          </button>
        )}
      </div>

      <div className="flex items-center justify-between gap-2">
        <div
          role="radiogroup"
          aria-label={t.sortLabel}
          className="inline-flex items-center rounded-full border border-border/60 bg-surface/65 p-0.5"
        >
          {SORT_OPTIONS.map((option, idx) => {
            const active = sortBy === option;
            return (
              <button
                key={option}
                ref={(el) => {
                  sortRadioRefs.current[idx] = el;
                }}
                type="button"
                role="radio"
                aria-checked={active}
                tabIndex={active ? 0 : -1}
                onClick={() => setSortBy(option)}
                onKeyDown={(e) => handleSortRadioKeyDown(e, idx)}
                className={cn(
                  "pressable relative inline-flex h-6.5 items-center rounded-full px-2.5 text-[11.5px] font-medium transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                  active ? "text-foreground" : "text-muted-foreground hover:text-foreground",
                )}
              >
                {active && (
                  <m.span
                    layoutId="pages-sort-pill"
                    transition={NAV_PILL_SPRING}
                    className="jade-pill-active absolute inset-0 rounded-full"
                  />
                )}
                <span className="relative z-10">{SORT_LABELS[option]}</span>
              </button>
            );
          })}
        </div>

        {listQuery.data && (
          <span className="px-1 font-mono text-[11px] text-muted-foreground/75 tabular-nums">
            {hasFilter ? `${filtered.length}/${allPages.length}` : allPages.length}
          </span>
        )}
      </div>
    </div>
  );

  const list = listQuery.isPending ? (
    <div className="flex flex-col gap-2 p-3">
      <Skeleton className="h-18 w-full rounded-2xl" />
      <Skeleton className="h-18 w-full rounded-2xl" />
      <Skeleton className="h-18 w-full rounded-2xl" />
    </div>
  ) : listQuery.isError ? (
    <div className="p-3">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle className="flex items-center justify-between gap-2">
          <span>{copy.common.loadFailed(listQuery.error.message)}</span>
          <Button
            type="button"
            variant="outline"
            size="xs"
            className="rounded-full"
            onClick={() => void listQuery.refetch()}
          >
            {copy.common.retry}
          </Button>
        </AlertTitle>
      </Alert>
    </div>
  ) : filtered.length === 0 ? (
    <div className="flex flex-col items-center gap-2.5 px-4 py-8 text-center">
      <p className="text-xs text-muted-foreground">{allPages.length === 0 ? t.empty : t.emptyFiltered}</p>
      {hasFilter && (
        <Button type="button" variant="outline" size="sm" onClick={clearSearch} className="rounded-full">
          <RotateCcw data-icon="inline-start" />
          {t.clearFilters}
        </Button>
      )}
    </div>
  ) : (
    <ul aria-label={t.listLabel} className="flex flex-col gap-1 p-2.5">
      {filtered.map((item) => {
        const selected = item.slug === activeSlug;
        return (
          <li key={item.slug}>
            <Link
              to={pagePath(item.slug)}
              aria-current={selected ? "page" : undefined}
              className={cn(
                "pressable relative flex w-full flex-col gap-1 rounded-2xl px-3 py-2.5 text-left no-underline transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                selected ? "text-foreground" : "text-muted-foreground hover:bg-muted/50 hover:text-foreground",
              )}
            >
              {selected && (
                <m.span
                  layoutId="page-nav-pill"
                  transition={NAV_PILL_SPRING}
                  className="jade-pill-active absolute inset-0 rounded-2xl"
                />
              )}
              <span
                className={cn(
                  "relative z-10 truncate text-[13.5px]",
                  selected ? "font-semibold text-foreground" : "font-medium text-foreground/90",
                )}
              >
                {item.title || item.slug}
              </span>
              {item.summary && (
                <span className="relative z-10 line-clamp-2 text-xs leading-relaxed text-muted-foreground">
                  {item.summary}
                </span>
              )}
              <span className="relative z-10 flex items-center gap-1.5 pt-0.5 font-mono text-[11px] text-muted-foreground/80 tabular-nums">
                {item.updated && (
                  <>
                    <span>{item.updated}</span>
                    <span>·</span>
                  </>
                )}
                <span>{t.lines(item.lines)}</span>
              </span>
            </Link>
          </li>
        );
      })}
    </ul>
  );

  const displayTitle = parsed?.frontMatter.title || detailMeta?.title || detailQuery.data?.slug || "";
  const displaySummary = parsed?.frontMatter.summary || detailMeta?.summary || "";
  const displayUpdated = parsed?.frontMatter.updated || detailMeta?.updated || "";
  const hasRelated = related.workstreams.length > 0 || related.pages.length > 0;
  const isMissingPage =
    detailQuery.isError && detailQuery.error instanceof ApiError && detailQuery.error.status === 404;

  const detail = !activeSlug ? (
    <div className="flex flex-1 items-center justify-center p-8">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <FileText />
          </EmptyMedia>
          <EmptyTitle>{t.title}</EmptyTitle>
          <EmptyDescription>{t.pickPrompt}</EmptyDescription>
        </EmptyHeader>
      </Empty>
    </div>
  ) : detailQuery.isPending ? (
    <div className="mx-auto flex w-full max-w-5xl flex-col gap-3 px-8 py-7">
      <Skeleton className="h-8 w-64 rounded-xl" />
      <Skeleton className="h-4 w-full" />
      <Skeleton className="h-4 w-5/6" />
    </div>
  ) : isMissingPage ? (
    <div className="flex flex-1 items-center justify-center p-8">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <FileText />
          </EmptyMedia>
          <EmptyTitle>{t.missingLink(activeSlug)}</EmptyTitle>
          <EmptyDescription>{t.missingLinkDesc}</EmptyDescription>
        </EmptyHeader>
      </Empty>
    </div>
  ) : detailQuery.isError ? (
    <div className="mx-auto w-full max-w-5xl px-8 py-7">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle className="flex items-center justify-between gap-2">
          <span>{copy.common.loadFailed(detailQuery.error.message)}</span>
          <Button
            type="button"
            variant="outline"
            size="xs"
            className="rounded-full"
            onClick={() => void detailQuery.refetch()}
          >
            {copy.common.retry}
          </Button>
        </AlertTitle>
      </Alert>
    </div>
  ) : (
    <div className="mx-auto flex w-full max-w-5xl flex-col px-8 py-7">
      <m.div
        key={detailQuery.data.slug}
        initial={{ opacity: 0, y: 6 }}
        animate={{ opacity: 1, y: 0 }}
        transition={PANEL_SWAP}
        className="flex flex-col gap-6"
      >
        <header className="flex flex-col gap-3 border-b border-border/55 pb-5">
          <div className="flex flex-wrap items-start justify-between gap-3">
            <h1 className="min-w-0 flex-1 text-xl font-semibold tracking-[-0.02em] text-foreground">{displayTitle}</h1>
            <div className="flex shrink-0 flex-wrap items-center gap-2">
              {detailMeta?.path && (
                <CopyButton
                  value={detailMeta.path}
                  label={t.copyPath}
                  variant="outline"
                  size="sm"
                  showText
                  className="rounded-full"
                />
              )}
              <CopyButton
                value={detailQuery.data.text}
                label={t.copyMarkdown}
                variant="outline"
                size="sm"
                showText
                className="rounded-full"
              />
            </div>
          </div>

          {displaySummary && <p className="text-sm leading-relaxed text-muted-foreground">{displaySummary}</p>}

          <div className="flex flex-wrap items-center gap-2 font-mono text-xs text-muted-foreground tabular-nums">
            <span>{detailQuery.data.slug}</span>
            {displayUpdated && (
              <>
                <span>·</span>
                <span>
                  {t.updated} {displayUpdated}
                </span>
              </>
            )}
            {detailMeta && (
              <>
                <span>·</span>
                <span>{t.lines(detailMeta.lines)}</span>
              </>
            )}
          </div>

          {hasRelated && (
            <div className="flex flex-wrap items-center gap-1.5 pt-0.5">
              <span className="mr-0.5 text-xs text-muted-foreground">{t.related}</span>
              {related.workstreams.map((ws) => (
                <Link
                  key={ws.id}
                  to={workstreamPath(ws.slug)}
                  className="pressable inline-flex h-7 max-w-full items-center gap-1.5 rounded-full border border-border/65 bg-surface/70 px-2.5 font-mono text-xs font-medium text-foreground/85 no-underline transition-colors hover:border-primary/45 hover:bg-card hover:text-foreground"
                >
                  <WorkstreamStatusIcon status={ws.status || "active"} className="size-3.5" />
                  <span className="truncate">{ws.slug}</span>
                </Link>
              ))}
              {related.pages.map((page) => (
                <Link
                  key={page.id}
                  to={pagePath(page.slug)}
                  className="pressable inline-flex h-7 max-w-full items-center gap-1.5 rounded-full border border-border/65 bg-surface/70 px-2.5 text-xs font-medium text-foreground/85 no-underline transition-colors hover:border-primary/45 hover:bg-card hover:text-foreground"
                >
                  <FileText className="size-3 shrink-0 text-muted-foreground" aria-hidden="true" />
                  <span className="truncate">{page.title || page.slug}</span>
                </Link>
              ))}
            </div>
          )}
        </header>

        <MarkdownView markdown={parsed?.body ?? detailQuery.data.text} />
      </m.div>
    </div>
  );

  return (
    <SplitPane header={header} list={list} detail={detail} detailScrollKey={detailQuery.data?.slug ?? activeSlug} />
  );
}
