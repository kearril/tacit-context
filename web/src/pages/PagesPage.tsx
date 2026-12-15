import { useQuery } from "@tanstack/react-query";
import { AlertTriangle, FileText, Search } from "lucide-react";
import { useMemo, useState } from "react";
import { Link, useParams } from "react-router";
import { api, call } from "@/api/client";
import { queryKeys } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { CopyButton } from "@/components/CopyButton";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Empty, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { copy } from "@/copy";
import { stripFrontMatter } from "@/lib/format";
import { pagePath } from "@/lib/routes";
import { cn } from "@/lib/utils";

const t = copy.pages;

type SortBy = "updated" | "title";

export function PagesPage() {
  const { slug } = useParams();
  const [filterText, setFilterText] = useState("");
  const [sortBy, setSortBy] = useState<SortBy>("updated");

  const listQuery = useQuery({
    queryKey: queryKeys.pages,
    queryFn: () => call(api.GET("/api/pages")),
    staleTime: 15_000,
  });

  const filtered = useMemo(() => {
    const items = [...(listQuery.data?.pages ?? [])];
    const needle = filterText.trim().toLowerCase();
    const matched = needle
      ? items.filter(
          (p) =>
            p.title.toLowerCase().includes(needle) ||
            p.slug.toLowerCase().includes(needle) ||
            (p.summary ?? "").toLowerCase().includes(needle),
        )
      : items;
    if (sortBy === "title") {
      matched.sort((a, b) => a.title.localeCompare(b.title, "zh-CN"));
    } else {
      matched.sort((a, b) => (b.updated ?? "").localeCompare(a.updated ?? ""));
    }
    return matched;
  }, [listQuery.data, filterText, sortBy]);

  const activeSlug = slug ?? filtered[0]?.slug ?? null;
  const activeMeta = useMemo(
    () => (listQuery.data?.pages ?? []).find((p) => p.slug === activeSlug) ?? null,
    [listQuery.data, activeSlug],
  );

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
    staleTime: 15_000,
  });

  const parsed = useMemo(() => (detailQuery.data ? stripFrontMatter(detailQuery.data.text) : null), [detailQuery.data]);

  const header = (
    <div className="flex flex-col gap-2.5">
      <div className="flex items-center justify-between">
        <span className="text-sm font-semibold">{t.title}</span>
        {listQuery.data && (
          <span className="font-mono text-xs text-muted-foreground tabular-nums">
            {filtered.length}/{listQuery.data.pages.length}
          </span>
        )}
      </div>
      <div className="relative">
        <Search className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
        <Input
          type="search"
          aria-label={t.filterPlaceholder}
          placeholder={t.filterPlaceholder}
          value={filterText}
          onChange={(e) => setFilterText(e.target.value)}
          className="h-8 pl-8 text-[13px]"
        />
      </div>
      <ToggleGroup
        aria-label={t.sortLabel}
        value={[sortBy]}
        onValueChange={(vals) => {
          const next = vals[0] as SortBy | undefined;
          if (next) {
            setSortBy(next);
          }
        }}
        size="sm"
        variant="outline"
        className="w-full"
      >
        <ToggleGroupItem value="updated" className="flex-1 text-xs">
          {t.sortUpdated}
        </ToggleGroupItem>
        <ToggleGroupItem value="title" className="flex-1 text-xs">
          {t.sortTitle}
        </ToggleGroupItem>
      </ToggleGroup>
    </div>
  );

  const list = listQuery.isPending ? (
    <div className="flex flex-col gap-2 p-3">
      <Skeleton className="h-16 w-full" />
      <Skeleton className="h-16 w-full" />
      <Skeleton className="h-16 w-full" />
    </div>
  ) : listQuery.isError ? (
    <div className="p-3">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle>{copy.common.loadFailed(listQuery.error.message)}</AlertTitle>
      </Alert>
    </div>
  ) : filtered.length === 0 ? (
    <div className="p-6 text-center text-xs text-muted-foreground">
      {listQuery.data.pages.length === 0 ? t.empty : t.emptyFiltered}
    </div>
  ) : (
    <ul className="flex flex-col gap-0.5 p-2">
      {filtered.map((item) => {
        const selected = item.slug === activeSlug;
        return (
          <li key={item.slug} className="list-row-virtual">
            <Link
              to={pagePath(item.slug)}
              aria-current={selected ? "page" : undefined}
              className={cn(
                "flex w-full flex-col gap-1 rounded-md px-2.5 py-2.5 text-left no-underline transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                selected ? "bg-accent text-accent-foreground" : "text-foreground hover:bg-muted",
              )}
            >
              <span className="truncate text-[13.5px] font-medium">{item.title || item.slug}</span>
              {item.summary && <span className="line-clamp-2 text-xs text-muted-foreground">{item.summary}</span>}
              <span className="flex items-center gap-2 font-mono text-[11px] text-muted-foreground tabular-nums">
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
      <Skeleton className="h-8 w-64" />
      <Skeleton className="h-4 w-full" />
      <Skeleton className="h-4 w-5/6" />
    </div>
  ) : detailQuery.isError ? (
    <div className="mx-auto w-full max-w-5xl px-8 py-7">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle>{copy.common.loadFailed(detailQuery.error.message)}</AlertTitle>
      </Alert>
    </div>
  ) : (
    <div className="mx-auto flex w-full max-w-5xl flex-col gap-6 px-8 py-7">
      <header className="flex flex-col gap-2 border-b border-border pb-4">
        <div className="flex items-start justify-between gap-4">
          <h1 className="text-xl font-semibold tracking-[-0.02em]">
            {parsed?.frontMatter.title ?? activeMeta?.title ?? detailQuery.data.slug}
          </h1>
          <div className="flex shrink-0 items-center gap-1.5">
            {activeMeta?.path && (
              <CopyButton value={activeMeta.path} label={t.copyPath} variant="outline" size="sm" showText />
            )}
            <CopyButton value={detailQuery.data.text} variant="ghost" size="icon-sm" />
          </div>
        </div>
        {(parsed?.frontMatter.summary ?? activeMeta?.summary) && (
          <p className="text-sm text-muted-foreground">{parsed?.frontMatter.summary ?? activeMeta?.summary}</p>
        )}
        <div className="flex flex-wrap items-center gap-2 font-mono text-xs text-muted-foreground tabular-nums">
          <span>{detailQuery.data.slug}</span>
          {(parsed?.frontMatter.updated ?? activeMeta?.updated) && (
            <>
              <span>·</span>
              <span>
                {t.updated} {parsed?.frontMatter.updated ?? activeMeta?.updated}
              </span>
            </>
          )}
          {activeMeta && (
            <>
              <span>·</span>
              <span>{t.lines(activeMeta.lines)}</span>
            </>
          )}
        </div>
      </header>

      <MarkdownView markdown={parsed?.body ?? detailQuery.data.text} />
    </div>
  );

  return <SplitPane header={header} list={list} detail={detail} detailScrollKey={activeSlug} />;
}
