import { useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { AlertTriangle, Folder, MessageSquareText, RefreshCw, Search, Wrench } from "lucide-react";
import { memo, useDeferredValue, useEffect, useMemo, useRef, useState } from "react";
import { Link, useParams, useSearchParams } from "react-router";
import { toast } from "sonner";
import { api, call } from "@/api/client";
import { queryKeys, useRawScanMutation } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ClientIcon } from "@/components/ClientIcon";
import { CopyButton } from "@/components/CopyButton";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectGroup, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { formatClock, formatDateTime, formatShortDate } from "@/lib/format";
import { rawSessionPath } from "@/lib/routes";
import { cn } from "@/lib/utils";

const t = copy.raw;
const PAGE_SIZE = 80;
const LIST_INITIAL_COUNT = 40;
const LIST_BATCH_STEP = 60;
const EMPTY_TURNS: readonly ParsedTurn[] = [];
const PARSED_PAGE_CACHE = new WeakMap<readonly string[], readonly ParsedTurn[]>();

function parsePageLines(lines: readonly string[]): readonly ParsedTurn[] {
  const cached = PARSED_PAGE_CACHE.get(lines);
  if (cached) return cached;
  const parsed = lines.map(parseJsonlLine).filter((turn) => turn.role !== "meta");
  PARSED_PAGE_CACHE.set(lines, parsed);
  return parsed;
}

interface ParsedTurn {
  readonly role: string;
  readonly ts?: string;
  readonly text?: string;
  readonly summary?: string;
  readonly title?: string;
  readonly cwd?: string;
  readonly rawLine: string;
}

function parseJsonlLine(line: string): ParsedTurn {
  try {
    const obj = JSON.parse(line) as Record<string, unknown>;
    return {
      role: typeof obj.role === "string" ? obj.role : "unknown",
      ts: typeof obj.ts === "string" ? obj.ts : undefined,
      text: typeof obj.text === "string" ? obj.text : undefined,
      summary: typeof obj.summary === "string" ? obj.summary : undefined,
      title: typeof obj.title === "string" ? obj.title : undefined,
      cwd: typeof obj.cwd === "string" ? obj.cwd : undefined,
      rawLine: line,
    };
  } catch {
    return { role: "raw", text: line, rawLine: line };
  }
}

const TranscriptTurnRow = memo(function TranscriptTurnRow({ turn }: { readonly turn: ParsedTurn }) {
  if (turn.role === "tool") {
    return (
      <li className="turn-row-virtual flex items-start gap-2 rounded-md border border-border/80 bg-surface/60 px-3 py-2 font-mono text-xs text-muted-foreground">
        <Wrench className="mt-0.5 size-3.5 shrink-0 opacity-70" aria-hidden="true" />
        <span className="min-w-0 flex-1 [overflow-wrap:anywhere]">{turn.summary ?? turn.text ?? turn.rawLine}</span>
        {turn.ts && <span className="shrink-0 tabular-nums">{formatClock(turn.ts)}</span>}
      </li>
    );
  }

  const isUser = turn.role === "user";
  return (
    <li
      className={cn(
        "turn-row-virtual flex flex-col gap-1.5 rounded-lg px-4 py-3",
        isUser ? "border border-border/80 bg-surface" : "bg-transparent px-1 py-1",
      )}
    >
      <div className="flex items-center justify-between gap-2">
        <Badge variant={isUser ? "secondary" : "outline"} className="h-5 px-1.5 text-[11px]">
          {t.roles[turn.role] ?? turn.role}
        </Badge>
        {turn.ts && (
          <span className="font-mono text-[11px] text-muted-foreground tabular-nums">{formatClock(turn.ts)}</span>
        )}
      </div>
      {isUser ? (
        <p className="text-[14px] leading-relaxed [overflow-wrap:anywhere] whitespace-pre-wrap text-foreground">
          {turn.text ?? ""}
        </p>
      ) : (
        <MarkdownView markdown={turn.text ?? ""} className="text-[14px]" />
      )}
    </li>
  );
});

export function RawPage() {
  const params = useParams();
  const [searchParams, setSearchParams] = useSearchParams();
  const selectedId = params["*"] || null;

  const [filterText, setFilterText] = useState("");
  const [machineFilter, setMachineFilter] = useState("all");
  const clientFilter = searchParams.get("client") ?? "all";
  const filterKey = `${machineFilter}\0${clientFilter}\0${filterText}`;
  const [listWindow, setListWindow] = useState({ key: filterKey, count: LIST_INITIAL_COUNT });
  const loadMoreListRef = useRef<HTMLDivElement>(null);

  function setClientFilter(next: string) {
    setSearchParams(
      (prev) => {
        const updated = new URLSearchParams(prev);
        if (next === "all") {
          updated.delete("client");
        } else {
          updated.set("client", next);
        }
        return updated;
      },
      { replace: true },
    );
  }

  const sessionsQuery = useQuery({
    queryKey: queryKeys.rawSessions,
    queryFn: () => call(api.GET("/api/raw")),
    staleTime: 15_000,
  });

  const scanMutation = useRawScanMutation();

  const machines = useMemo(() => {
    const set = new Set<string>();
    for (const s of sessionsQuery.data?.sessions ?? []) {
      set.add(s.machine);
    }
    return [...set].sort();
  }, [sessionsQuery.data]);

  const clients = useMemo(() => {
    const set = new Set<string>();
    for (const s of sessionsQuery.data?.sessions ?? []) {
      set.add(s.client);
    }
    return [...set].sort();
  }, [sessionsQuery.data]);

  const filtered = useMemo(() => {
    const items = sessionsQuery.data?.sessions ?? [];
    const needle = filterText.trim().toLowerCase();
    return items.filter((item) => {
      if (machineFilter !== "all" && item.machine !== machineFilter) {
        return false;
      }
      if (clientFilter !== "all" && item.client !== clientFilter) {
        return false;
      }
      if (!needle) {
        return true;
      }
      return (
        (item.title ?? "").toLowerCase().includes(needle) ||
        (item.project ?? "").toLowerCase().includes(needle) ||
        (item.cwd ?? "").toLowerCase().includes(needle) ||
        item.id.toLowerCase().includes(needle)
      );
    });
  }, [sessionsQuery.data, machineFilter, clientFilter, filterText]);

  const activeId = selectedId ?? filtered[0]?.id ?? null;
  const activeSession = useMemo(
    () => (sessionsQuery.data?.sessions ?? []).find((s) => s.id === activeId) ?? null,
    [sessionsQuery.data, activeId],
  );

  useDocumentTitle(activeSession?.title ? `${activeSession.title} · ${t.title}` : t.title);

  const linesQuery = useInfiniteQuery({
    queryKey: queryKeys.rawTranscript(activeId),
    queryFn: ({ pageParam }) => {
      if (!activeId) {
        return Promise.reject(new Error("Missing session id"));
      }
      return call(
        api.GET("/api/raw/lines", {
          params: { query: { id: activeId, from: pageParam, limit: PAGE_SIZE } },
        }),
      );
    },
    initialPageParam: 1,
    getNextPageParam: (lastPage) => (lastPage.to < lastPage.total ? lastPage.to + 1 : undefined),
    enabled: activeId !== null,
    staleTime: 30_000,
  });

  const turns = useMemo(() => {
    const pages = linesQuery.data?.pages;
    if (!pages || pages.length === 0) return EMPTY_TURNS;
    if (pages.length === 1) return parsePageLines(pages[0].lines);
    return pages.flatMap((p) => parsePageLines(p.lines));
  }, [linesQuery.data]);

  // Defer Markdown-heavy transcript turns (including on cached remount) so top-bar pill and route slide never stall.
  const deferredTurns = useDeferredValue(turns, EMPTY_TURNS);
  const isTurnsStale = deferredTurns !== turns;

  const selectedIndex = activeId ? filtered.findIndex((s) => s.id === activeId) : -1;
  const minVisibleCount = selectedIndex >= 0 ? Math.max(LIST_INITIAL_COUNT, selectedIndex + 10) : LIST_INITIAL_COUNT;
  const visibleCount = Math.max(minVisibleCount, listWindow.key === filterKey ? listWindow.count : LIST_INITIAL_COUNT);

  const visibleSessions = useMemo(() => filtered.slice(0, visibleCount), [filtered, visibleCount]);
  const hasMoreSessions = visibleCount < filtered.length;

  useEffect(() => {
    const sentinel = loadMoreListRef.current;
    if (!sentinel || !hasMoreSessions || typeof IntersectionObserver === "undefined") {
      return;
    }
    const scrollRoot = sentinel.closest<HTMLElement>("[data-split-scroll]");
    const io = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting)) {
          setListWindow((prev) => ({
            key: filterKey,
            count:
              Math.max(minVisibleCount, prev.key === filterKey ? prev.count : LIST_INITIAL_COUNT) + LIST_BATCH_STEP,
          }));
        }
      },
      { root: scrollRoot, rootMargin: "240px" },
    );
    io.observe(sentinel);
    return () => io.disconnect();
  }, [filterKey, hasMoreSessions, minVisibleCount, visibleCount]);

  const firstPage = linesQuery.data?.pages[0];
  const totalLines = firstPage?.total ?? activeSession?.entries ?? 0;
  const loadedLines = linesQuery.data?.pages.reduce((sum, p) => sum + p.lines.length, 0) ?? 0;

  function handleScan() {
    scanMutation.mutate(undefined, {
      onSuccess: (res) => {
        const added = res.clients.reduce((sum, c) => sum + c.added, 0);
        toast.success(t.scanDone(added));
      },
      onError: (err) => {
        toast.error(err instanceof Error ? err.message : String(err));
      },
    });
  }

  const header = (
    <div className="flex flex-col gap-2.5">
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <span className="text-sm font-semibold">{t.title}</span>
          {sessionsQuery.data && (
            <span className="font-mono text-xs text-muted-foreground tabular-nums">
              {filtered.length}/{sessionsQuery.data.sessions.length}
            </span>
          )}
        </div>
        <Tooltip>
          <TooltipTrigger
            render={
              <Button
                variant="ghost"
                size="icon-sm"
                aria-label={t.scan}
                disabled={scanMutation.isPending}
                onClick={handleScan}
              >
                {scanMutation.isPending ? <Spinner /> : <RefreshCw />}
              </Button>
            }
          />
          <TooltipContent side="bottom">{scanMutation.isPending ? t.scanning : t.scan}</TooltipContent>
        </Tooltip>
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

      <div className="grid grid-cols-2 gap-1.5">
        <Select value={machineFilter} onValueChange={(v) => setMachineFilter(v ?? "all")}>
          <SelectTrigger size="sm" aria-label={t.allMachines} className="w-full text-xs">
            <SelectValue>{machineFilter === "all" ? t.allMachines : machineFilter}</SelectValue>
          </SelectTrigger>
          <SelectContent>
            <SelectGroup>
              <SelectItem value="all">{t.allMachines}</SelectItem>
              {machines.map((m) => (
                <SelectItem key={m} value={m}>
                  {m}
                </SelectItem>
              ))}
            </SelectGroup>
          </SelectContent>
        </Select>

        <Select value={clientFilter} onValueChange={(v) => setClientFilter(v ?? "all")}>
          <SelectTrigger size="sm" aria-label={t.allClients} className="w-full text-xs">
            <SelectValue>{clientFilter === "all" ? t.allClients : clientDisplayName(clientFilter)}</SelectValue>
          </SelectTrigger>
          <SelectContent>
            <SelectGroup>
              <SelectItem value="all">{t.allClients}</SelectItem>
              {clients.map((c) => (
                <SelectItem key={c} value={c}>
                  {clientDisplayName(c)}
                </SelectItem>
              ))}
            </SelectGroup>
          </SelectContent>
        </Select>
      </div>
    </div>
  );

  const list = sessionsQuery.isPending ? (
    <div className="flex flex-col gap-2 p-3">
      <Skeleton className="h-16 w-full" />
      <Skeleton className="h-16 w-full" />
      <Skeleton className="h-16 w-full" />
    </div>
  ) : sessionsQuery.isError ? (
    <div className="p-3">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle>{copy.common.loadFailed(sessionsQuery.error.message)}</AlertTitle>
      </Alert>
    </div>
  ) : filtered.length === 0 ? (
    <div className="p-6 text-center text-xs text-muted-foreground">
      {sessionsQuery.data.sessions.length === 0 ? t.empty : t.emptyFiltered}
    </div>
  ) : (
    <ul className="flex flex-col gap-0.5 p-2">
      {visibleSessions.map((session) => {
        const selected = session.id === activeId;
        return (
          <li key={session.id} className="list-row-virtual">
            <Link
              to={{
                pathname: rawSessionPath(session.id),
                search: searchParams.size ? `?${searchParams.toString()}` : "",
              }}
              aria-current={selected ? "page" : undefined}
              className={cn(
                "flex w-full flex-col gap-1 rounded-md px-2.5 py-2.5 text-left no-underline transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                selected ? "bg-accent text-accent-foreground" : "text-foreground hover:bg-muted",
              )}
            >
              <div className="flex items-start gap-2">
                <ClientIcon client={session.client} className="mt-0.5" />
                <span className="line-clamp-2 flex-1 text-[13px] leading-snug font-medium">
                  {session.title || session.id}
                </span>
              </div>
              <div className="flex items-center justify-between gap-2 pl-5.5 font-mono text-[11px] text-muted-foreground tabular-nums">
                <span className="truncate">
                  {session.machine}
                  {session.project ? `/${session.project}` : ""}
                </span>
                <span className="shrink-0">
                  {formatShortDate(session.ended ?? session.started)} · {t.entries(session.entries)}
                </span>
              </div>
            </Link>
          </li>
        );
      })}
      {hasMoreSessions && (
        <li aria-hidden="true">
          <div ref={loadMoreListRef} className="h-4" />
        </li>
      )}
    </ul>
  );

  const detail = !activeId ? (
    <div className="flex flex-1 items-center justify-center p-8">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <MessageSquareText />
          </EmptyMedia>
          <EmptyTitle>{t.title}</EmptyTitle>
          <EmptyDescription>{t.pickPrompt}</EmptyDescription>
        </EmptyHeader>
      </Empty>
    </div>
  ) : linesQuery.isPending ? (
    <div className="mx-auto flex w-full max-w-6xl flex-col gap-3 px-8 py-7">
      <Skeleton className="h-8 w-72" />
      <Skeleton className="h-20 w-full" />
      <Skeleton className="h-28 w-full" />
    </div>
  ) : linesQuery.isError ? (
    <div className="mx-auto w-full max-w-6xl px-8 py-7">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle>{copy.common.loadFailed(linesQuery.error.message)}</AlertTitle>
      </Alert>
    </div>
  ) : (
    <div className="mx-auto flex w-full max-w-6xl flex-col gap-5 px-8 py-7">
      <header className="flex flex-col gap-2 border-b border-border pb-4">
        <div className="flex items-start justify-between gap-3">
          <h1 className="text-lg font-semibold tracking-[-0.02em]">
            {firstPage?.title || activeSession?.title || activeId}
          </h1>
          <CopyButton value={activeId} label={t.copyId} variant="outline" size="sm" showText />
        </div>
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
          {activeSession && (
            <span className="inline-flex items-center gap-1.5">
              <ClientIcon client={activeSession.client} />
              {clientDisplayName(activeSession.client)} · <span className="font-mono">{activeSession.machine}</span>
            </span>
          )}
          {(firstPage?.cwd || activeSession?.cwd) && (
            <span className="inline-flex items-center gap-1 font-mono">
              <Folder className="size-3" aria-hidden="true" />
              {firstPage?.cwd || activeSession?.cwd}
            </span>
          )}
          {activeSession?.started && (
            <span className="font-mono tabular-nums">
              {formatDateTime(activeSession.started)}
              {activeSession.ended ? ` — ${formatClock(activeSession.ended)}` : ""}
            </span>
          )}
          <span className="font-mono tabular-nums">{t.showing(loadedLines, totalLines)}</span>
        </div>
      </header>

      <ol className={cn("flex flex-col gap-4 transition-opacity duration-150", isTurnsStale && "opacity-55")}>
        {deferredTurns.map((turn, idx) => (
          <TranscriptTurnRow key={idx} turn={turn} />
        ))}
      </ol>

      {linesQuery.hasNextPage && (
        <div className="flex justify-center pt-2 pb-6">
          <Button
            variant="outline"
            size="sm"
            className="pressable"
            disabled={linesQuery.isFetchingNextPage}
            onClick={() => void linesQuery.fetchNextPage()}
          >
            {linesQuery.isFetchingNextPage && <Spinner data-icon="inline-start" />}
            {linesQuery.isFetchingNextPage ? t.loadingMore : t.loadMore}
          </Button>
        </div>
      )}
    </div>
  );

  return (
    <SplitPane listClassName="w-80 xl:w-92" header={header} list={list} detail={detail} detailScrollKey={activeId} />
  );
}
