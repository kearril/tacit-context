import { keepPreviousData, useInfiniteQuery, useQuery } from "@tanstack/react-query";
import {
  AlertTriangle,
  ArrowDown,
  ChevronDown,
  ChevronRight,
  Folder,
  MessageSquareText,
  Monitor,
  RotateCcw,
  Search,
  Trash2,
  Wrench,
  X,
} from "lucide-react";
import * as m from "motion/react-m";
import { memo, useCallback, useDeferredValue, useEffect, useMemo, useRef, useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import { toast } from "sonner";
import { api, ApiError, call } from "@/api/client";
import { queryKeys, useClearRawMutation, useStatus } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ClientIcon } from "@/components/ClientIcon";
import { CopyButton } from "@/components/CopyButton";
import { DetailSwap } from "@/components/DetailSwap";
import { FloatingOutlineRail, type OutlineRailItem } from "@/components/FloatingOutlineRail";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { Alert, AlertTitle } from "@/components/ui/alert";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { TooltipHint } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { formatClock, formatDateTime, formatShortDate } from "@/lib/format";
import { NAV_PILL_SPRING } from "@/lib/motion";
import { paths, rawSessionPath } from "@/lib/routes";
import { cn } from "@/lib/utils";

const t = copy.raw;
const PAGE_SIZE = 80;
const LIST_INITIAL_COUNT = 40;
const LIST_BATCH_STEP = 60;
const EMPTY_TURNS: readonly ParsedTurn[] = [];
const PARSED_PAGE_CACHE = new WeakMap<readonly string[], readonly ParsedTurn[]>();

interface ParsedTurn {
  readonly lineNumber: number;
  readonly role: string;
  readonly ts?: string;
  readonly text?: string;
  readonly summary?: string;
  readonly title?: string;
  readonly cwd?: string;
  readonly rawLine: string;
}

type TranscriptEntry =
  | { readonly kind: "turn"; readonly id: number; readonly turn: ParsedTurn }
  | { readonly kind: "tools"; readonly id: number; readonly turns: readonly ParsedTurn[] };

interface ToolExpandState {
  readonly sessionId: string | null;
  readonly expandAll: boolean;
  readonly overrides: Readonly<Record<number, boolean>>;
}

function parseJsonlLine(line: string, lineNumber: number): ParsedTurn {
  try {
    const parsed: unknown = JSON.parse(line);
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
      return { lineNumber, role: "raw", text: line, rawLine: line };
    }
    const obj = parsed as Record<string, unknown>;
    return {
      lineNumber,
      role: typeof obj.role === "string" ? obj.role : "unknown",
      ts: typeof obj.ts === "string" ? obj.ts : undefined,
      text: typeof obj.text === "string" ? obj.text : undefined,
      summary: typeof obj.summary === "string" ? obj.summary : undefined,
      title: typeof obj.title === "string" ? obj.title : undefined,
      cwd: typeof obj.cwd === "string" ? obj.cwd : undefined,
      rawLine: line,
    };
  } catch {
    return { lineNumber, role: "raw", text: line, rawLine: line };
  }
}

function parsePageLines(lines: readonly string[], fromLine: number): readonly ParsedTurn[] {
  const cached = PARSED_PAGE_CACHE.get(lines);
  if (cached) return cached;
  const parsed = lines.map((line, idx) => parseJsonlLine(line, fromLine + idx)).filter((turn) => turn.role !== "meta");
  PARSED_PAGE_CACHE.set(lines, parsed);
  return parsed;
}

function groupTranscriptTurns(turns: readonly ParsedTurn[]): readonly TranscriptEntry[] {
  const entries: TranscriptEntry[] = [];
  let i = 0;
  while (i < turns.length) {
    const current = turns[i];
    if (current.role === "tool") {
      const start = i;
      const group: ParsedTurn[] = [];
      while (i < turns.length && turns[i].role === "tool") {
        group.push(turns[i]);
        i += 1;
      }
      entries.push({ kind: "tools", id: start, turns: group });
    } else {
      entries.push({ kind: "turn", id: i, turn: current });
      i += 1;
    }
  }
  return entries;
}

function toggleSetValue(prev: ReadonlySet<string>, value: string): ReadonlySet<string> {
  const next = new Set(prev);
  if (next.has(value)) {
    next.delete(value);
  } else {
    next.add(value);
  }
  return next;
}

const ToolGroupRow = memo(function ToolGroupRow({
  groupId,
  turns,
  open,
  onToggle,
}: {
  readonly groupId: number;
  readonly turns: readonly ParsedTurn[];
  readonly open: boolean;
  readonly onToggle: (groupId: number, nextOpen: boolean) => void;
}) {
  const first = turns[0];
  const last = turns[turns.length - 1];
  const preview = first?.summary ?? first?.text ?? first?.rawLine ?? "";
  const firstTime = first?.ts ? formatClock(first.ts) : "";
  const lastTime = last?.ts ? formatClock(last.ts) : "";
  const timeLabel =
    firstTime && lastTime && firstTime !== lastTime ? `${firstTime}–${lastTime}` : firstTime || lastTime || null;

  return (
    <li className="turn-row-virtual min-w-0">
      <details
        className="raw-tool-group group min-w-0 rounded-2xl bg-surface/65 text-xs text-muted-foreground transition-colors open:bg-surface/75 hover:bg-surface/85"
        open={open}
        onToggle={(event) => {
          const nextOpen = event.currentTarget.open;
          if (nextOpen !== open) {
            onToggle(groupId, nextOpen);
          }
        }}
      >
        <summary className="flex cursor-pointer items-center gap-2 rounded-2xl px-3.5 py-2 select-none focus-visible:outline-2 focus-visible:outline-ring">
          <ChevronRight
            className="size-3.5 shrink-0 text-muted-foreground/75 transition-transform duration-150 group-open:rotate-90"
            aria-hidden="true"
          />
          <Wrench className="size-3.5 shrink-0 opacity-70" aria-hidden="true" />
          <span className="shrink-0 font-medium text-foreground/80">{t.toolGroupSummary(turns.length)}</span>
          {preview && (
            <span className="min-w-0 flex-1 truncate font-mono text-[11.5px] text-muted-foreground/80">{preview}</span>
          )}
          {timeLabel && <span className="shrink-0 font-mono text-[11px] tabular-nums">{timeLabel}</span>}
        </summary>
        <ul className="divide-y divide-border/40 border-t border-border/45 px-3.5 py-1 font-mono text-[11.5px]">
          {turns.map((turn, idx) => (
            <li key={idx} className="flex items-start gap-2.5 py-1.5">
              <span className="min-w-0 flex-1 leading-relaxed [overflow-wrap:anywhere] text-foreground/80">
                {turn.summary ?? turn.text ?? turn.rawLine}
              </span>
              {turn.ts && (
                <span className="shrink-0 text-[11px] text-muted-foreground/80 tabular-nums">
                  {formatClock(turn.ts)}
                </span>
              )}
            </li>
          ))}
        </ul>
      </details>
    </li>
  );
});

const USER_COLLAPSE_CHARS = 520;
const USER_COLLAPSE_LINES = 10;

function isLongUserText(text: string): boolean {
  if (text.length > USER_COLLAPSE_CHARS) {
    return true;
  }
  let lines = 1;
  for (let i = 0; i < text.length; i++) {
    if (text.charCodeAt(i) === 10) {
      lines += 1;
      if (lines > USER_COLLAPSE_LINES) {
        return true;
      }
    }
  }
  return false;
}

function summarizePromptText(text: string | undefined): string {
  if (!text) {
    return "";
  }
  const firstLine = text
    .split("\n")
    .map((line) => line.trim())
    .find((line) => line.length > 0);
  return firstLine ?? text.trim();
}

const TranscriptTurnRow = memo(function TranscriptTurnRow({
  entryId,
  turn,
  client,
}: {
  readonly entryId: number;
  readonly turn: ParsedTurn;
  readonly client: string | null;
}) {
  const isUser = turn.role === "user";
  const isAssistant = turn.role === "assistant";
  const roleLabel = isAssistant && client ? clientDisplayName(client) : (t.roles[turn.role] ?? turn.role);
  const text = turn.text ?? "";
  const collapsible = isUser && isLongUserText(text);
  const [expanded, setExpanded] = useState(false);

  return (
    <li
      data-turn-id={entryId}
      data-line={turn.lineNumber}
      className={cn(
        "turn-row-virtual flex min-w-0 scroll-mt-4 flex-col gap-2",
        isUser ? "rounded-2xl bg-surface/85 px-4.5 py-3.5" : "px-1 py-0.5",
      )}
    >
      <div className="flex items-center justify-between gap-2 text-xs text-muted-foreground">
        <span className="inline-flex items-center gap-1.5 font-medium text-foreground/80">
          {isAssistant && client && <ClientIcon client={client} className="size-3.5" />}
          <span>{roleLabel}</span>
        </span>
        {turn.ts && <span className="font-mono text-[11px] tabular-nums">{formatClock(turn.ts)}</span>}
      </div>
      {isUser ? (
        <div className="flex flex-col gap-2">
          <div className={cn(collapsible && !expanded && "relative max-h-48 overflow-hidden")}>
            <p className="text-[14.5px] leading-relaxed [overflow-wrap:anywhere] whitespace-pre-wrap text-foreground">
              {text}
            </p>
            {collapsible && !expanded && (
              <div
                aria-hidden="true"
                className="pointer-events-none absolute inset-x-0 bottom-0 h-14 bg-gradient-to-t from-surface to-transparent"
              />
            )}
          </div>
          {collapsible && (
            <button
              type="button"
              aria-expanded={expanded}
              onClick={() => setExpanded((prev) => !prev)}
              className="pressable inline-flex items-center gap-1 self-start rounded-full px-2 py-0.5 text-xs font-medium text-muted-foreground transition-colors hover:bg-muted/75 hover:text-foreground"
            >
              <ChevronDown
                className={cn("size-3.5 transition-transform duration-150", expanded && "rotate-180")}
                aria-hidden="true"
              />
              <span>{expanded ? t.collapseUserText : t.expandUserText}</span>
            </button>
          )}
        </div>
      ) : (
        <MarkdownView markdown={text} compactHeadings className="text-[14.5px]" />
      )}
    </li>
  );
});

export function RawPage() {
  const params = useParams();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const selectedId = params["*"] || null;

  const [filterText, setFilterText] = useState("");
  const deferredFilter = useDeferredValue(filterText);
  const [selectedMachines, setSelectedMachines] = useState<ReadonlySet<string>>(() => new Set());
  const [deleteDialogSessionId, setDeleteDialogSessionId] = useState<string | null>(null);
  const [toolState, setToolState] = useState<ToolExpandState>({
    sessionId: null,
    expandAll: false,
    overrides: {},
  });

  const selectedIdRef = useRef(selectedId);
  useEffect(() => {
    selectedIdRef.current = selectedId;
  }, [selectedId]);

  const searchInputRef = useRef<HTMLInputElement>(null);
  const detailRootRef = useRef<HTMLDivElement>(null);
  const loadMoreListRef = useRef<HTMLDivElement>(null);
  const loadMoreTurnsRef = useRef<HTMLDivElement>(null);
  const jumpTargetLineRef = useRef<{ readonly sessionId: string; readonly line: number } | null>(null);
  const pendingScrollRef = useRef<{ readonly sessionId: string; readonly target: number | "bottom" } | null>(null);

  const selectedClients = useMemo(() => {
    const set = new Set<string>();
    for (const value of searchParams.getAll("client")) {
      const trimmed = value.trim();
      if (trimmed && trimmed !== "all") {
        set.add(trimmed);
      }
    }
    return set;
  }, [searchParams]);

  function toggleClientFilter(client: string) {
    setSearchParams(
      (prev) => {
        const updated = new URLSearchParams(prev);
        const next = new Set(updated.getAll("client").filter((c) => c && c !== "all"));
        if (next.has(client)) {
          next.delete(client);
        } else {
          next.add(client);
        }
        updated.delete("client");
        for (const item of [...next].sort()) {
          updated.append("client", item);
        }
        return updated;
      },
      { replace: true },
    );
  }

  function clearAllFilters() {
    setFilterText("");
    setSelectedMachines(new Set());
    if (selectedClients.size > 0) {
      setSearchParams(
        (prev) => {
          const updated = new URLSearchParams(prev);
          updated.delete("client");
          return updated;
        },
        { replace: true },
      );
    }
  }

  function clearSearch() {
    setFilterText("");
    searchInputRef.current?.focus();
  }

  const statusQuery = useStatus();
  const sessionsQuery = useQuery({
    queryKey: queryKeys.rawSessions,
    queryFn: () => call(api.GET("/api/raw")),
    staleTime: 15_000,
  });
  const clearRawMutation = useClearRawMutation();

  const allSessions = useMemo(() => sessionsQuery.data?.sessions ?? [], [sessionsQuery.data]);

  const clients = useMemo(() => {
    const set = new Set<string>();
    for (const s of allSessions) {
      set.add(s.client);
    }
    return [...set].sort();
  }, [allSessions]);

  const machines = useMemo(() => {
    const set = new Set<string>();
    for (const s of allSessions) {
      set.add(s.machine);
    }
    return [...set].sort();
  }, [allSessions]);

  const effectiveMachines = useMemo(() => {
    if (selectedMachines.size === 0 || machines.length === 0) return selectedMachines;
    const valid = new Set(machines);
    const pruned = new Set<string>();
    for (const machine of selectedMachines) {
      if (valid.has(machine)) pruned.add(machine);
    }
    return pruned;
  }, [selectedMachines, machines]);

  const hasToggleFilters = selectedClients.size > 0 || effectiveMachines.size > 0;
  const hasAnyFilter = hasToggleFilters || filterText.trim().length > 0;

  const filterKey = `${[...effectiveMachines].sort().join(",")}\0${[...selectedClients].sort().join(",")}\0${deferredFilter}`;
  const [listWindow, setListWindow] = useState({ key: filterKey, count: LIST_INITIAL_COUNT });

  const filtered = useMemo(() => {
    const needle = deferredFilter.trim().toLowerCase();
    return allSessions.filter((item) => {
      if (effectiveMachines.size > 0 && !effectiveMachines.has(item.machine)) {
        return false;
      }
      if (selectedClients.size > 0 && !selectedClients.has(item.client)) {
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
  }, [allSessions, effectiveMachines, selectedClients, deferredFilter]);

  const activeId = selectedId ?? filtered[0]?.id ?? null;
  const activeSession = useMemo(() => allSessions.find((s) => s.id === activeId) ?? null, [allSessions, activeId]);

  useDocumentTitle(activeSession?.title ? `${activeSession.title} · ${t.title}` : t.title);

  const outlineQuery = useQuery({
    queryKey: queryKeys.rawOutline(activeId),
    queryFn: () => {
      if (!activeId) {
        return Promise.reject(new Error("Missing session id"));
      }
      return call(api.GET("/api/raw/outline", { params: { query: { id: activeId } } }));
    },
    enabled: activeId !== null,
    placeholderData: keepPreviousData,
    retry: (failureCount, error) => !(error instanceof ApiError && error.status === 404) && failureCount < 1,
    staleTime: 30_000,
  });

  const linesQuery = useInfiniteQuery({
    queryKey: queryKeys.rawTranscript(activeId),
    queryFn: ({ pageParam }) => {
      if (!activeId) {
        return Promise.reject(new Error("Missing session id"));
      }
      const pendingJump = jumpTargetLineRef.current;
      const targetLine = pendingJump?.sessionId === activeId ? pendingJump.line : null;
      if (pendingJump?.sessionId === activeId) {
        jumpTargetLineRef.current = null;
      }
      const limit =
        pageParam > 1 && targetLine !== null && targetLine >= pageParam
          ? Math.max(PAGE_SIZE, targetLine - pageParam + PAGE_SIZE)
          : PAGE_SIZE;
      return call(
        api.GET("/api/raw/lines", {
          params: { query: { id: activeId, from: pageParam, limit } },
        }),
      );
    },
    initialPageParam: 1,
    getNextPageParam: (lastPage) => (lastPage.to < lastPage.total ? lastPage.to + 1 : undefined),
    enabled: activeId !== null,
    placeholderData: keepPreviousData,
    // Skip retry on 404 so removed or missing sessions settle immediately instead of lingering on placeholder data.
    retry: (failureCount, error) => !(error instanceof ApiError && error.status === 404) && failureCount < 1,
    staleTime: 30_000,
  });

  const firstPage = linesQuery.data?.pages[0];
  const lastLoadedPage = linesQuery.data?.pages[linesQuery.data.pages.length - 1];
  const loadedId = firstPage?.id ?? null;
  const loadedToLine = lastLoadedPage?.to ?? 0;
  const detailSession = useMemo(() => allSessions.find((s) => s.id === loadedId) ?? null, [allSessions, loadedId]);

  const turns = useMemo(() => {
    const pages = linesQuery.data?.pages;
    if (!pages || pages.length === 0) return EMPTY_TURNS;
    if (pages.length === 1) return parsePageLines(pages[0].lines, pages[0].from);
    return pages.flatMap((p) => parsePageLines(p.lines, p.from));
  }, [linesQuery.data]);

  // Defer Markdown-heavy transcript turns (including on cached remount) so top-bar pill and route slide never stall.
  const deferredTurns = useDeferredValue(turns, EMPTY_TURNS);
  const isTurnsStale = deferredTurns !== turns;

  const transcriptEntries = useMemo(() => groupTranscriptTurns(deferredTurns), [deferredTurns]);

  const { toolGroupIds, totalToolCalls, loadedUserPrompts } = useMemo(() => {
    const ids: number[] = [];
    const prompts: {
      readonly lineNumber: number;
      readonly number: number;
      readonly preview: string;
      readonly ts?: string;
    }[] = [];
    let count = 0;
    for (const entry of transcriptEntries) {
      if (entry.kind === "tools") {
        ids.push(entry.id);
        count += entry.turns.length;
      } else if (entry.turn.role === "user") {
        prompts.push({
          lineNumber: entry.turn.lineNumber,
          number: prompts.length + 1,
          preview: summarizePromptText(entry.turn.text),
          ts: entry.turn.ts,
        });
      }
    }
    return { toolGroupIds: ids, totalToolCalls: count, loadedUserPrompts: prompts };
  }, [transcriptEntries]);

  const activeToolExpandAll = toolState.sessionId === loadedId ? toolState.expandAll : false;
  const activeToolOverrides = useMemo(
    () => (toolState.sessionId === loadedId ? toolState.overrides : {}),
    [toolState, loadedId],
  );

  const allToolGroupsOpen =
    toolGroupIds.length > 0 && toolGroupIds.every((id) => activeToolOverrides[id] ?? activeToolExpandAll);

  function handleToggleAllTools() {
    setToolState({
      sessionId: loadedId,
      expandAll: !allToolGroupsOpen,
      overrides: {},
    });
  }

  const handleToggleToolGroup = useCallback(
    (groupId: number, nextOpen: boolean) => {
      setToolState((prev) => {
        const sameSession = prev.sessionId === loadedId;
        return {
          sessionId: loadedId,
          expandAll: sameSession ? prev.expandAll : false,
          overrides: { ...(sameSession ? prev.overrides : {}), [groupId]: nextOpen },
        };
      });
    },
    [loadedId],
  );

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

  const { hasNextPage, isFetchingNextPage, isFetchNextPageError, isPlaceholderData, fetchNextPage } = linesQuery;
  const isStaleSession = isPlaceholderData || (activeId !== null && loadedId !== activeId);

  // Seamlessly load subsequent transcript chunks as the user scrolls near the bottom.
  useEffect(() => {
    const sentinel = loadMoreTurnsRef.current;
    if (
      !sentinel ||
      !hasNextPage ||
      isFetchingNextPage ||
      isFetchNextPageError ||
      isStaleSession ||
      isTurnsStale ||
      typeof IntersectionObserver === "undefined"
    ) {
      return;
    }
    const scrollRoot = sentinel.closest<HTMLElement>("[data-split-scroll]");
    const io = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting)) {
          io.disconnect();
          void fetchNextPage();
        }
      },
      { root: scrollRoot, rootMargin: "320px" },
    );
    io.observe(sentinel);
    return () => io.disconnect();
  }, [loadedId, hasNextPage, isFetchingNextPage, isFetchNextPageError, isStaleSession, isTurnsStale, fetchNextPage]);

  const totalLines = firstPage?.total ?? detailSession?.entries ?? 0;
  const loadedLines = linesQuery.data?.pages.reduce((sum, p) => sum + p.lines.length, 0) ?? 0;
  const remainingLines = Math.max(0, totalLines - loadedLines);

  const localMachine = statusQuery.data?.machine ?? null;
  const detailMachine = detailSession?.machine ?? (loadedId ? (loadedId.split("/")[0] ?? null) : null);
  const canDeleteDetail = Boolean(loadedId && localMachine && detailMachine && detailMachine === localMachine);
  const detailTitle = firstPage?.title || detailSession?.title || loadedId || "";
  const detailCwd = firstPage?.cwd || detailSession?.cwd || null;
  const isMissingSession =
    linesQuery.isError && linesQuery.error instanceof ApiError && linesQuery.error.status === 404;

  const isDeleteDialogOpen = !isStaleSession && loadedId !== null && deleteDialogSessionId === loadedId;

  function handleDeleteDialogOpenChange(nextOpen: boolean) {
    if (!nextOpen && clearRawMutation.isPending) return;
    if (nextOpen && isStaleSession) return;
    setDeleteDialogSessionId(nextOpen ? loadedId : null);
  }

  function handleDeleteSession() {
    if (isStaleSession || !loadedId || !canDeleteDetail || clearRawMutation.isPending) return;
    const deletedId = loadedId;
    const currentIndex = filtered.findIndex((s) => s.id === deletedId);
    const nextSession = currentIndex >= 0 ? (filtered[currentIndex + 1] ?? filtered[currentIndex - 1] ?? null) : null;

    clearRawMutation.mutate(
      { id: deletedId },
      {
        onSuccess: () => {
          setDeleteDialogSessionId((prev) => (prev === deletedId ? null : prev));
          toast.success(t.deleteDone);
          if (selectedIdRef.current === deletedId) {
            void navigate(
              {
                pathname: nextSession ? rawSessionPath(nextSession.id) : paths.raw,
                search: searchParams.size ? `?${searchParams.toString()}` : "",
              },
              { replace: true },
            );
          }
        },
        onError: (err) => {
          toast.error(err instanceof Error ? err.message : String(err));
        },
      },
    );
  }

  const header = (
    <div className="flex flex-col gap-3">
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

      {(clients.length > 0 || machines.length > 0) && (
        <div className="flex flex-col gap-2.5">
          {clients.length > 0 && (
            <div className="flex flex-col gap-1.5">
              <div className="flex items-center justify-between px-1">
                <span className="text-[11px] font-medium tracking-wide text-muted-foreground">{t.filterClients}</span>
                <div className="flex items-center gap-2">
                  {hasAnyFilter && (
                    <button
                      type="button"
                      onClick={clearAllFilters}
                      className="pressable inline-flex items-center gap-1 rounded-full px-1.5 py-0.5 text-[11px] font-medium text-muted-foreground transition-colors hover:bg-muted/65 hover:text-foreground"
                    >
                      <RotateCcw className="size-2.5" aria-hidden="true" />
                      <span>{t.clearFilters}</span>
                    </button>
                  )}
                  {sessionsQuery.data && (
                    <span className="font-mono text-[11px] text-muted-foreground/75 tabular-nums">
                      {hasAnyFilter ? `${filtered.length}/${allSessions.length}` : allSessions.length}
                    </span>
                  )}
                </div>
              </div>
              <div role="group" aria-label={t.filterClients} className="flex flex-wrap gap-1.5">
                {clients.map((client) => {
                  const active = selectedClients.has(client);
                  return (
                    <button
                      key={client}
                      type="button"
                      aria-pressed={active}
                      onClick={() => toggleClientFilter(client)}
                      className={cn(
                        "pressable inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-[12px] font-medium transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                        active
                          ? "jade-pill-active text-foreground ring-1 ring-primary/35"
                          : "bg-muted/50 text-muted-foreground hover:bg-muted/85 hover:text-foreground",
                      )}
                    >
                      <ClientIcon client={client} className="size-3.5" />
                      <span>{clientDisplayName(client)}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          )}

          {machines.length > 0 && (
            <div className="flex flex-col gap-1.5">
              <div className="flex items-center justify-between px-1">
                <span className="text-[11px] font-medium tracking-wide text-muted-foreground">{t.filterMachines}</span>
              </div>
              <div role="group" aria-label={t.filterMachines} className="flex flex-wrap gap-1.5">
                {machines.map((machine) => {
                  const active = effectiveMachines.has(machine);
                  return (
                    <button
                      key={machine}
                      type="button"
                      aria-pressed={active}
                      onClick={() => setSelectedMachines((prev) => toggleSetValue(prev, machine))}
                      className={cn(
                        "pressable inline-flex h-7 max-w-full items-center gap-1.5 rounded-full px-2.5 font-mono text-[11.5px] font-medium transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                        active
                          ? "jade-pill-active text-foreground ring-1 ring-primary/35"
                          : "bg-muted/50 text-muted-foreground hover:bg-muted/85 hover:text-foreground",
                      )}
                    >
                      <Monitor className="size-3 shrink-0 opacity-75" aria-hidden="true" />
                      <span className="truncate">{machine}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          )}
        </div>
      )}
    </div>
  );

  const list = sessionsQuery.isPending ? (
    <div className="flex flex-col gap-2 p-3">
      <Skeleton className="h-16 w-full rounded-2xl" />
      <Skeleton className="h-16 w-full rounded-2xl" />
      <Skeleton className="h-16 w-full rounded-2xl" />
    </div>
  ) : sessionsQuery.isError ? (
    <div className="p-3">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle className="flex items-center justify-between gap-2">
          <span>{copy.common.loadFailed(sessionsQuery.error.message)}</span>
          <Button type="button" variant="outline" size="xs" onClick={() => void sessionsQuery.refetch()}>
            {copy.common.retry}
          </Button>
        </AlertTitle>
      </Alert>
    </div>
  ) : filtered.length === 0 ? (
    <div className="flex flex-col items-center gap-2.5 px-4 py-8 text-center">
      <p className="text-xs text-muted-foreground">{allSessions.length === 0 ? t.empty : t.emptyFiltered}</p>
      {hasAnyFilter && (
        <Button type="button" variant="outline" size="sm" onClick={clearAllFilters}>
          <RotateCcw data-icon="inline-start" />
          {t.clearFilters}
        </Button>
      )}
    </div>
  ) : (
    <ul aria-label={t.listLabel} className="flex flex-col gap-1 p-2.5">
      {visibleSessions.map((session) => {
        const selected = session.id === activeId;
        return (
          <li key={session.id}>
            <Link
              to={{
                pathname: rawSessionPath(session.id),
                search: searchParams.size ? `?${searchParams.toString()}` : "",
              }}
              aria-current={selected ? "page" : undefined}
              className={cn(
                "pressable relative flex w-full flex-col gap-1 rounded-xl px-3 py-2.5 text-left no-underline transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                selected ? "text-foreground" : "text-muted-foreground hover:bg-muted/50 hover:text-foreground",
              )}
            >
              {selected && (
                <m.span
                  layoutId="raw-nav-pill"
                  transition={NAV_PILL_SPRING}
                  className="jade-pill-active absolute inset-0 rounded-xl"
                />
              )}
              <div className="relative z-10 flex items-start gap-2">
                <ClientIcon client={session.client} className="mt-0.5" />
                <span
                  className={cn(
                    "line-clamp-2 flex-1 text-[13px] leading-snug",
                    selected ? "font-semibold text-foreground" : "font-medium text-foreground/90",
                  )}
                >
                  {session.title || session.id}
                </span>
              </div>
              <div className="relative z-10 flex items-center justify-between gap-2 pl-5.5 font-mono text-[11px] text-muted-foreground/80 tabular-nums">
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

  const deleteControl = loadedId ? (
    canDeleteDetail ? (
      <AlertDialog open={isDeleteDialogOpen} onOpenChange={handleDeleteDialogOpenChange}>
        <AlertDialogTrigger
          render={
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="text-muted-foreground hover:border-destructive/45 hover:bg-destructive/10 hover:text-destructive"
              disabled={clearRawMutation.isPending || isStaleSession}
            >
              {clearRawMutation.isPending ? <Spinner data-icon="inline-start" /> : <Trash2 data-icon="inline-start" />}
              {t.deleteSession}
            </Button>
          }
        />
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t.deleteConfirmTitle}</AlertDialogTitle>
            <AlertDialogDescription>{t.deleteConfirmBody(detailTitle)}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel size="sm" disabled={clearRawMutation.isPending}>
              {copy.common.cancel}
            </AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              size="sm"
              disabled={clearRawMutation.isPending}
              onClick={handleDeleteSession}
            >
              {clearRawMutation.isPending && <Spinner data-icon="inline-start" />}
              {t.deleteConfirmAction}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    ) : (
      <TooltipHint content={localMachine ? t.deleteOnlyLocal(localMachine) : null} side="bottom">
        <span
          tabIndex={localMachine ? 0 : undefined}
          className="inline-flex rounded-md focus-visible:outline-2 focus-visible:outline-ring"
        >
          <Button type="button" variant="outline" size="sm" disabled>
            <Trash2 data-icon="inline-start" />
            {t.deleteSession}
          </Button>
        </span>
      </TooltipHint>
    )
  ) : null;

  const activeOutline = outlineQuery.data && outlineQuery.data.id === loadedId ? outlineQuery.data : null;

  const promptRailItems = useMemo<readonly OutlineRailItem[]>(() => {
    if (activeOutline && activeOutline.turns.length > 0) {
      return activeOutline.turns.map((turn) => ({
        id: String(turn.lineFrom),
        label: turn.userPreview?.trim() || t.roles.user || "User",
        level: 1,
        prefix: `#${turn.turn}`,
        meta: turn.timestamp ? formatClock(turn.timestamp) : undefined,
      }));
    }
    return loadedUserPrompts.map((item) => ({
      id: String(item.lineNumber),
      label: item.preview || t.roles.user || "User",
      level: 1,
      prefix: `#${item.number}`,
      meta: item.ts ? formatClock(item.ts) : undefined,
    }));
  }, [activeOutline, loadedUserPrompts]);

  const resolveTurnElement = useCallback((lineId: string) => {
    const activeLayer =
      detailRootRef.current?.querySelector<HTMLElement>('[aria-hidden="false"]') ?? detailRootRef.current;
    return activeLayer?.querySelector<HTMLElement>(`[data-line="${lineId}"]`) ?? null;
  }, []);

  const scrollDetailToBottom = useCallback(() => {
    const root = detailRootRef.current;
    if (!root) {
      return;
    }
    const activeLayer = root.querySelector<HTMLElement>('[aria-hidden="false"]') ?? root;
    const scrollContainer =
      activeLayer.closest<HTMLElement>("[data-split-scroll]") ?? root.closest<HTMLElement>("[data-split-scroll]");
    const behavior: ScrollBehavior = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches
      ? "auto"
      : "smooth";
    if (scrollContainer) {
      if (typeof scrollContainer.scrollTo === "function") {
        scrollContainer.scrollTo({ top: scrollContainer.scrollHeight, behavior });
      } else {
        scrollContainer.scrollTop = scrollContainer.scrollHeight;
      }
      return;
    }
    const items = activeLayer.querySelectorAll<HTMLElement>("ol > li");
    const lastItem = items.length > 0 ? items[items.length - 1] : null;
    lastItem?.scrollIntoView({ behavior, block: "end" });
  }, []);

  useEffect(() => {
    if (jumpTargetLineRef.current && jumpTargetLineRef.current.sessionId !== activeId) {
      jumpTargetLineRef.current = null;
    }
    if (pendingScrollRef.current && pendingScrollRef.current.sessionId !== activeId) {
      pendingScrollRef.current = null;
    }
  }, [activeId]);

  useEffect(() => {
    if (isFetchNextPageError) {
      jumpTargetLineRef.current = null;
      pendingScrollRef.current = null;
    }
  }, [isFetchNextPageError]);

  // Complete deferred jump once the requested line range finishes loading and renders.
  useEffect(() => {
    const pending = pendingScrollRef.current;
    if (!pending || pending.sessionId !== loadedId || isStaleSession || isTurnsStale) {
      return;
    }
    if (pending.target === "bottom") {
      if (hasNextPage) {
        return;
      }
      scrollDetailToBottom();
      pendingScrollRef.current = null;
      return;
    }
    const targetEl = resolveTurnElement(String(pending.target));
    if (targetEl) {
      targetEl.scrollIntoView({ behavior: "smooth", block: "start" });
      pendingScrollRef.current = null;
    } else if (!hasNextPage) {
      pendingScrollRef.current = null;
    }
  }, [loadedId, isStaleSession, isTurnsStale, hasNextPage, deferredTurns, resolveTurnElement, scrollDetailToBottom]);

  const handleSelectPromptLine = useCallback(
    (lineId: string) => {
      const targetLine = Number.parseInt(lineId, 10);
      if (Number.isNaN(targetLine) || !loadedId) {
        return;
      }
      const existing = resolveTurnElement(lineId);
      if (existing) {
        existing.scrollIntoView({ behavior: "smooth", block: "start" });
        return;
      }
      if (hasNextPage && targetLine > loadedToLine) {
        jumpTargetLineRef.current = { sessionId: loadedId, line: targetLine };
        pendingScrollRef.current = { sessionId: loadedId, target: targetLine };
        void fetchNextPage();
      }
    },
    [loadedId, loadedToLine, hasNextPage, fetchNextPage, resolveTurnElement],
  );

  function jumpToBottom(close: () => void) {
    if (hasNextPage && loadedId && totalLines > loadedToLine) {
      jumpTargetLineRef.current = { sessionId: loadedId, line: totalLines };
      pendingScrollRef.current = { sessionId: loadedId, target: "bottom" };
      void fetchNextPage();
    } else {
      scrollDetailToBottom();
    }
    close();
  }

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
    <div className="mx-auto flex w-full max-w-3xl flex-col gap-3 px-8 py-7">
      <Skeleton className="h-8 w-72 rounded-xl" />
      <Skeleton className="h-20 w-full rounded-2xl" />
      <Skeleton className="h-28 w-full rounded-2xl" />
    </div>
  ) : isMissingSession ? (
    <div className="flex flex-1 items-center justify-center p-8">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <MessageSquareText />
          </EmptyMedia>
          <EmptyTitle>{t.missingSession}</EmptyTitle>
          <EmptyDescription>{t.missingSessionDesc}</EmptyDescription>
        </EmptyHeader>
      </Empty>
    </div>
  ) : linesQuery.isError && !linesQuery.data ? (
    <div className="mx-auto w-full max-w-3xl px-8 py-7">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle className="flex items-center justify-between gap-2">
          <span>{copy.common.loadFailed(linesQuery.error.message)}</span>
          <Button type="button" variant="outline" size="xs" onClick={() => void linesQuery.refetch()}>
            {copy.common.retry}
          </Button>
        </AlertTitle>
      </Alert>
    </div>
  ) : (
    <div ref={detailRootRef} className="mx-auto flex w-full max-w-3xl min-w-0 flex-col px-8 py-7">
      <DetailSwap swapKey={loadedId ?? activeId}>
        <header className="flex flex-col gap-3 border-b border-border/55 pb-5">
          <div className="flex flex-wrap items-start justify-between gap-3">
            <h1 className="min-w-0 flex-1 text-xl font-semibold tracking-[-0.02em] text-foreground">{detailTitle}</h1>
            <div className="flex shrink-0 flex-wrap items-center gap-2">
              {totalToolCalls > 0 && (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  aria-expanded={allToolGroupsOpen}
                  onClick={handleToggleAllTools}
                  className={cn("pressable rounded-full", allToolGroupsOpen && "jade-pill-active text-foreground")}
                >
                  <Wrench data-icon="inline-start" />
                  {allToolGroupsOpen ? t.collapseTools(totalToolCalls) : t.expandTools(totalToolCalls)}
                </Button>
              )}
              {loadedId && !isStaleSession && (
                <CopyButton
                  value={loadedId}
                  label={t.copyId}
                  variant="outline"
                  size="sm"
                  showText
                  className="rounded-full"
                />
              )}
              {deleteControl}
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-x-2 gap-y-1.5 text-xs text-muted-foreground">
            {detailSession && (
              <span className="inline-flex items-center gap-1.5 text-foreground/85">
                <ClientIcon client={detailSession.client} className="size-3.5" />
                <span>{clientDisplayName(detailSession.client)}</span>
                <span aria-hidden="true" className="text-muted-foreground/55">
                  ·
                </span>
                <span className="font-mono text-muted-foreground">{detailSession.machine}</span>
              </span>
            )}
            {detailCwd && (
              <>
                {detailSession && (
                  <span aria-hidden="true" className="text-muted-foreground/55">
                    ·
                  </span>
                )}
                <span className="inline-flex min-w-0 items-center gap-1 font-mono">
                  <Folder className="size-3 shrink-0" aria-hidden="true" />
                  <span className="truncate">{detailCwd}</span>
                </span>
              </>
            )}
            {detailSession?.started && (
              <>
                {(detailSession || detailCwd) && (
                  <span aria-hidden="true" className="text-muted-foreground/55">
                    ·
                  </span>
                )}
                <span className="font-mono tabular-nums">
                  {formatDateTime(detailSession.started)}
                  {detailSession.ended ? ` — ${formatClock(detailSession.ended)}` : ""}
                </span>
              </>
            )}
            {(detailSession || detailCwd) && (
              <span aria-hidden="true" className="text-muted-foreground/55">
                ·
              </span>
            )}
            <span className="font-mono tabular-nums">{t.showing(loadedLines, totalLines)}</span>
          </div>
        </header>

        <ol className={cn("flex min-w-0 flex-col gap-4 transition-opacity duration-150", isTurnsStale && "opacity-55")}>
          {transcriptEntries.map((entry) =>
            entry.kind === "tools" ? (
              <ToolGroupRow
                key={`tools-${entry.id}`}
                groupId={entry.id}
                turns={entry.turns}
                open={activeToolOverrides[entry.id] ?? activeToolExpandAll}
                onToggle={handleToggleToolGroup}
              />
            ) : (
              <TranscriptTurnRow
                key={`turn-${entry.id}`}
                entryId={entry.id}
                turn={entry.turn}
                client={detailSession?.client ?? null}
              />
            ),
          )}
        </ol>

        {hasNextPage && !isStaleSession && (
          <div ref={loadMoreTurnsRef} className="flex flex-col items-center gap-2 pt-2 pb-6">
            {isFetchNextPageError && linesQuery.error && (
              <p className="text-xs text-status-error">{copy.common.loadFailed(linesQuery.error.message)}</p>
            )}
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={isFetchingNextPage}
              onClick={() => {
                void fetchNextPage();
              }}
            >
              {isFetchingNextPage && <Spinner data-icon="inline-start" />}
              {isFetchingNextPage
                ? t.loadingMore
                : isFetchNextPageError
                  ? copy.common.retry
                  : t.loadMore(remainingLines)}
            </Button>
          </div>
        )}
      </DetailSwap>
    </div>
  );

  const detailOverlay =
    loadedId && !linesQuery.isError && promptRailItems.length >= 2 ? (
      <FloatingOutlineRail
        title={t.promptNavTitle(promptRailItems.length)}
        ariaLabel={t.promptNav(promptRailItems.length)}
        items={promptRailItems}
        resetKey={loadedId}
        resolveTarget={resolveTurnElement}
        onSelect={handleSelectPromptLine}
        panelClassName="w-84"
        footer={(close) => (
          <button
            type="button"
            onClick={() => jumpToBottom(close)}
            className="pressable flex w-full items-center justify-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground focus:outline-none focus-visible:outline-2 focus-visible:outline-ring"
          >
            <ArrowDown className="size-3.5" aria-hidden="true" />
            <span>{hasNextPage ? t.promptNavLoadBottom(remainingLines) : t.promptNavJumpBottom}</span>
          </button>
        )}
      />
    ) : null;

  return (
    <SplitPane
      listClassName="w-80 xl:w-92"
      header={header}
      list={list}
      detail={detail}
      detailOverlay={detailOverlay}
      detailScrollKey={loadedId ?? activeId}
    />
  );
}
