import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, ArrowUpDown, FileText, Layers, Monitor, RotateCcw } from "lucide-react";
import * as m from "motion/react-m";
import { useEffect, useMemo, useRef, useState, type KeyboardEvent } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { toast } from "sonner";
import { api, call } from "@/api/client";
import { queryKeys } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { CopyButton } from "@/components/CopyButton";
import { DetailSwap } from "@/components/DetailSwap";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { WorkstreamStatusIcon } from "@/components/StatusIndicator";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyMedia, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { copy } from "@/copy";
import { stripFrontMatter } from "@/lib/markdown";
import { splitWorkstreamBody, type WorkstreamSection } from "@/lib/workstream";
import { NAV_PILL_SPRING } from "@/lib/motion";
import { pagePath, paths, workstreamPath } from "@/lib/routes";
import { cn } from "@/lib/utils";

const t = copy.workstreams;

const WORKSTREAM_STATUSES = ["active", "paused", "done"] as const;
type WorkstreamStatus = (typeof WORKSTREAM_STATUSES)[number];

function isWorkstreamStatus(value: string): value is WorkstreamStatus {
  return value === "active" || value === "paused" || value === "done";
}

function toggleStatus(prev: ReadonlySet<WorkstreamStatus>, value: WorkstreamStatus): ReadonlySet<WorkstreamStatus> {
  const next = new Set(prev);
  if (next.has(value)) {
    next.delete(value);
  } else {
    next.add(value);
  }
  return next;
}

function WorkstreamBodyView({
  sections,
  referencedSlugs,
}: {
  readonly sections: readonly WorkstreamSection[];
  readonly referencedSlugs: ReadonlySet<string>;
}) {
  const [logNewestFirst, setLogNewestFirst] = useState(false);

  const visible = sections.filter(
    (section) =>
      !(
        section.kind === "references" &&
        section.referenceSlugs !== undefined &&
        section.referenceSlugs.every((slug) => referencedSlugs.has(slug))
      ),
  );

  if (visible.length === 0) {
    return null;
  }

  return (
    <div className="flex flex-col gap-7">
      {visible.map((section, idx) => {
        if (section.kind === "state") {
          return (
            <section
              key={`${section.heading}-${idx}`}
              className="flex flex-col gap-2.5 rounded-2xl border border-border/45 bg-surface/60 px-5 py-4"
            >
              <h2 className="text-xs font-semibold tracking-wider text-muted-foreground uppercase">
                {section.heading}
              </h2>
              {section.markdown && <MarkdownView markdown={section.markdown} />}
            </section>
          );
        }

        if (section.kind === "log") {
          const totalLogEntries = (section.logBlocks ?? []).reduce(
            (sum, block) => sum + (block.kind === "entries" ? block.entries.length : 0),
            0,
          );
          return (
            <section key={`${section.heading}-${idx}`} className="flex flex-col gap-3">
              <div className="flex items-center justify-between gap-3 border-b border-border/55 pb-2">
                <h2 className="text-[17px] font-semibold tracking-[-0.018em] text-foreground">{section.heading}</h2>
                {totalLogEntries >= 2 && (
                  <button
                    type="button"
                    aria-pressed={logNewestFirst}
                    aria-label={logNewestFirst ? t.logOrderSwitchToOldest : t.logOrderSwitchToNewest}
                    onClick={() => setLogNewestFirst((prev) => !prev)}
                    className="pressable inline-flex items-center gap-1.5 rounded-full px-2.5 py-1 text-xs font-medium text-muted-foreground transition-colors hover:bg-muted/65 hover:text-foreground"
                  >
                    <ArrowUpDown className="size-3" aria-hidden="true" />
                    <span>{logNewestFirst ? t.logOrderNewest : t.logOrderOldest}</span>
                  </button>
                )}
              </div>
              {section.logBlocks?.map((block, blockIdx) => {
                if (block.kind === "markdown") {
                  return <MarkdownView key={`md-${blockIdx}`} markdown={block.markdown} />;
                }
                const hasMachine = block.entries.some((entry) => Boolean(entry.machine));
                const orderedEntries = logNewestFirst ? [...block.entries].reverse() : block.entries;
                return (
                  <ol key={`log-${blockIdx}`} className="flex flex-col divide-y divide-border/40">
                    {orderedEntries.map((entry, entryIdx) => (
                      <li
                        key={`${entry.date}-${entryIdx}`}
                        className="flex flex-col gap-1.5 py-3 first:pt-1 last:pb-0 sm:flex-row sm:items-baseline sm:gap-4"
                      >
                        <div
                          className={cn(
                            "flex shrink-0 flex-wrap items-center gap-x-2 gap-y-1 sm:flex-col sm:items-start",
                            hasMachine ? "sm:w-34" : "sm:w-24",
                          )}
                        >
                          <time className="font-mono text-xs font-medium text-foreground/80 tabular-nums">
                            {entry.date}
                          </time>
                          {entry.machine && (
                            <span className="inline-flex max-w-full min-w-0 items-center gap-1 font-mono text-[11px] text-muted-foreground">
                              <Monitor className="size-3 shrink-0 opacity-70" aria-hidden="true" />
                              <span className="truncate">{entry.machine}</span>
                            </span>
                          )}
                        </div>
                        <div className="min-w-0 flex-1">
                          <MarkdownView markdown={entry.text} />
                        </div>
                      </li>
                    ))}
                  </ol>
                );
              })}
            </section>
          );
        }

        return (
          <section key={`${section.heading}-${idx}`} className="flex flex-col gap-3">
            {section.heading && (
              <h2 className="border-b border-border/55 pb-2 text-[17px] font-semibold tracking-[-0.018em] text-foreground">
                {section.heading}
              </h2>
            )}
            {section.markdown && <MarkdownView markdown={section.markdown} />}
          </section>
        );
      })}
    </div>
  );
}

export function WorkstreamsPage() {
  const { name } = useParams();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const [selectedStatuses, setSelectedStatuses] = useState<ReadonlySet<WorkstreamStatus>>(() => new Set());
  const statusRadioRefs = useRef<(HTMLButtonElement | null)[]>([]);

  useDocumentTitle(name ? `${name} · ${t.title}` : t.title);

  const listQuery = useQuery({
    queryKey: queryKeys.workstreams,
    queryFn: () => call(api.GET("/api/workstreams")),
    staleTime: 15_000,
  });

  const allItems = useMemo(() => listQuery.data?.workstreams ?? [], [listQuery.data]);

  const statusCounts = useMemo(() => {
    const counts: Record<WorkstreamStatus, number> = { active: 0, paused: 0, done: 0 };
    for (const item of allItems) {
      if (isWorkstreamStatus(item.status)) {
        counts[item.status] += 1;
      }
    }
    return counts;
  }, [allItems]);

  const hasFilters = selectedStatuses.size > 0;

  const filtered = useMemo(() => {
    if (!hasFilters) {
      return allItems;
    }
    return allItems.filter((item) => isWorkstreamStatus(item.status) && selectedStatuses.has(item.status));
  }, [allItems, hasFilters, selectedStatuses]);

  const activeName = name ?? filtered[0]?.name ?? null;
  const activeNameRef = useRef(activeName);
  useEffect(() => {
    activeNameRef.current = activeName;
  }, [activeName]);

  const detailQuery = useQuery({
    queryKey: queryKeys.workstream(activeName ?? ""),
    queryFn: () => {
      if (!activeName) {
        return Promise.reject(new Error("Missing workstream name"));
      }
      return call(api.GET("/api/workstreams/{name}", { params: { path: { name: activeName } } }));
    },
    enabled: activeName !== null,
    placeholderData: keepPreviousData,
    staleTime: 15_000,
  });

  const setStatusMutation = useMutation({
    mutationFn: ({ targetName, nextStatus }: { readonly targetName: string; readonly nextStatus: WorkstreamStatus }) =>
      call(
        api.PUT("/api/workstreams/{name}/status", {
          params: { path: { name: targetName } },
          body: { status: nextStatus },
        }),
      ),
    onSuccess: (_res, { targetName, nextStatus }) => {
      if (activeNameRef.current === targetName) {
        toast.success(t.statusUpdated(t.statuses[nextStatus] ?? nextStatus));
      }
      void qc.invalidateQueries({ queryKey: queryKeys.workstreams });
      void qc.invalidateQueries({ queryKey: queryKeys.workstream(targetName) });
      void qc.invalidateQueries({ queryKey: queryKeys.pages });
      void qc.invalidateQueries({ queryKey: queryKeys.pagePrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.status });
    },
  });

  const resetMutation = setStatusMutation.reset;
  useEffect(() => {
    resetMutation();
  }, [activeName, resetMutation]);

  const isStaleDetail =
    detailQuery.isPlaceholderData ||
    (activeName !== null && detailQuery.data !== undefined && detailQuery.data.name !== activeName);
  const activeListItem = useMemo(
    () => allItems.find((w) => w.name === (detailQuery.data?.name ?? activeName)) ?? null,
    [allItems, activeName, detailQuery.data?.name],
  );
  const parsed = useMemo(() => (detailQuery.data ? stripFrontMatter(detailQuery.data.text) : null), [detailQuery.data]);
  const bodySections = useMemo(
    () => (detailQuery.data ? splitWorkstreamBody(parsed?.body ?? detailQuery.data.text) : []),
    [detailQuery.data, parsed],
  );

  const referencedSlugs = useMemo(
    () => new Set((detailQuery.data?.referencedPages ?? []).map((ref) => ref.slug)),
    [detailQuery.data],
  );

  const currentStatus = parsed?.frontMatter.status || activeListItem?.status || "active";
  const displaySummary = parsed?.frontMatter.summary || activeListItem?.summary || "";

  function clearFilters() {
    setSelectedStatuses(new Set());
  }

  function changeStatus(nextStatus: WorkstreamStatus) {
    if (nextStatus === currentStatus || !activeName || setStatusMutation.isPending || isStaleDetail) {
      return;
    }
    // Pin the viewed workstream in the URL so changing its status under an active filter does not jump away.
    if (!name) {
      void navigate(workstreamPath(activeName), { replace: true });
    }
    setStatusMutation.mutate({ targetName: activeName, nextStatus });
  }

  function handleStatusRadioKeyDown(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    let nextIndex: number | null = null;
    if (event.key === "ArrowRight" || event.key === "ArrowDown") {
      nextIndex = (index + 1) % WORKSTREAM_STATUSES.length;
    } else if (event.key === "ArrowLeft" || event.key === "ArrowUp") {
      nextIndex = (index - 1 + WORKSTREAM_STATUSES.length) % WORKSTREAM_STATUSES.length;
    } else if (event.key === "Home") {
      nextIndex = 0;
    } else if (event.key === "End") {
      nextIndex = WORKSTREAM_STATUSES.length - 1;
    }
    if (nextIndex === null) {
      return;
    }
    event.preventDefault();
    const nextStatus = WORKSTREAM_STATUSES[nextIndex];
    statusRadioRefs.current[nextIndex]?.focus();
    if (nextStatus) {
      changeStatus(nextStatus);
    }
  }

  const activeStatusIndex = isWorkstreamStatus(currentStatus) ? WORKSTREAM_STATUSES.indexOf(currentStatus) : 0;

  const list = (
    <div className="flex flex-col gap-3.5 p-3.5">
      <div className="flex flex-col gap-2 border-b border-border/50 pb-3.5">
        <div className="flex items-center justify-between px-1">
          <span className="text-[11px] font-medium tracking-wide text-muted-foreground">{t.statusFilterLabel}</span>
          <div className="flex items-center gap-2">
            {hasFilters && (
              <button
                type="button"
                onClick={clearFilters}
                className="pressable inline-flex items-center gap-1 rounded-full px-1.5 py-0.5 text-[11px] font-medium text-muted-foreground transition-colors hover:bg-muted/65 hover:text-foreground"
              >
                <RotateCcw className="size-2.5" aria-hidden="true" />
                <span>{t.clearFilters}</span>
              </button>
            )}
            {listQuery.data && (
              <span className="font-mono text-[11px] text-muted-foreground/75 tabular-nums">
                {hasFilters ? `${filtered.length}/${allItems.length}` : allItems.length}
              </span>
            )}
          </div>
        </div>
        <div role="group" aria-label={t.statusFilterLabel} className="flex flex-wrap gap-1.5">
          {WORKSTREAM_STATUSES.map((st) => {
            const active = selectedStatuses.has(st);
            return (
              <button
                key={st}
                type="button"
                aria-pressed={active}
                onClick={() => setSelectedStatuses((prev) => toggleStatus(prev, st))}
                className={cn(
                  "pressable inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-[12px] font-medium transition-colors",
                  active
                    ? "jade-pill-active text-foreground ring-1 ring-primary/35"
                    : "bg-muted/50 text-muted-foreground hover:bg-muted/85 hover:text-foreground",
                )}
              >
                <WorkstreamStatusIcon status={st} className="size-3.5" />
                <span>{t.statuses[st] ?? st}</span>
                {listQuery.data && (
                  <span className="font-mono text-[10.5px] tabular-nums opacity-65">{statusCounts[st]}</span>
                )}
              </button>
            );
          })}
        </div>
      </div>

      {listQuery.isPending ? (
        <div className="flex flex-col gap-2">
          <Skeleton className="h-16 w-full rounded-2xl" />
          <Skeleton className="h-16 w-full rounded-2xl" />
          <Skeleton className="h-16 w-full rounded-2xl" />
        </div>
      ) : listQuery.isError ? (
        <Alert variant="destructive">
          <AlertTriangle />
          <AlertTitle className="flex items-center justify-between gap-2">
            <span>{copy.common.loadFailed(listQuery.error.message)}</span>
            <Button type="button" variant="outline" size="xs" onClick={() => void listQuery.refetch()}>
              {copy.common.retry}
            </Button>
          </AlertTitle>
        </Alert>
      ) : filtered.length === 0 ? (
        <div className="flex flex-col items-center gap-2.5 px-3 py-8 text-center">
          <p className="text-xs text-muted-foreground">{allItems.length === 0 ? t.empty : t.emptyFiltered}</p>
          {hasFilters && (
            <Button type="button" variant="outline" size="sm" onClick={clearFilters}>
              <RotateCcw data-icon="inline-start" />
              {t.clearFilters}
            </Button>
          )}
        </div>
      ) : (
        <ul className="flex flex-col gap-1">
          {filtered.map((ws) => {
            const selected = ws.name === activeName;
            return (
              <li key={ws.name}>
                <Link
                  to={workstreamPath(ws.name)}
                  aria-current={selected ? "page" : undefined}
                  className={cn(
                    "pressable relative flex w-full flex-col gap-1 rounded-xl px-3 py-2.5 text-left no-underline transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                    selected ? "text-foreground" : "text-muted-foreground hover:bg-muted/50 hover:text-foreground",
                  )}
                >
                  {selected && (
                    <m.span
                      layoutId="workstream-nav-pill"
                      transition={NAV_PILL_SPRING}
                      className="jade-pill-active absolute inset-0 rounded-xl"
                    />
                  )}
                  <div className="relative z-10 flex items-center gap-2">
                    <WorkstreamStatusIcon status={ws.status} className="size-3.5" />
                    <span
                      className={cn(
                        "truncate font-mono text-[13px]",
                        selected ? "font-semibold text-foreground" : "font-medium text-foreground/90",
                      )}
                    >
                      {ws.name}
                    </span>
                  </div>
                  {ws.summary && (
                    <p className="relative z-10 line-clamp-2 pl-5.5 text-xs leading-relaxed text-muted-foreground">
                      {ws.summary}
                    </p>
                  )}
                </Link>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );

  const detail = !activeName ? (
    <div className="flex flex-1 items-center justify-center p-8">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <Layers />
          </EmptyMedia>
          <EmptyTitle>{t.title}</EmptyTitle>
          <EmptyDescription>{t.pickPrompt}</EmptyDescription>
        </EmptyHeader>
      </Empty>
    </div>
  ) : detailQuery.isPending ? (
    <div className="mx-auto flex w-full max-w-3xl flex-col gap-3 px-5 py-5 sm:px-8 sm:py-7">
      <Skeleton className="h-8 w-56 rounded-xl" />
      <Skeleton className="h-4 w-full" />
      <Skeleton className="h-4 w-5/6" />
    </div>
  ) : detailQuery.isError ? (
    <div className="mx-auto w-full max-w-3xl px-5 py-5 sm:px-8 sm:py-7">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle className="flex items-center justify-between gap-2">
          <span>{copy.common.loadFailed(detailQuery.error.message)}</span>
          <Button type="button" variant="outline" size="xs" onClick={() => void detailQuery.refetch()}>
            {copy.common.retry}
          </Button>
        </AlertTitle>
      </Alert>
    </div>
  ) : (
    <div className="mx-auto flex w-full max-w-3xl flex-col px-5 py-5 sm:px-8 sm:py-7">
      <DetailSwap swapKey={detailQuery.data.name}>
        <header className="flex flex-col gap-3 border-b border-border/55 pb-5">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex min-w-0 items-center gap-2.5">
              <WorkstreamStatusIcon status={currentStatus} className="size-4.5" />
              <h1 className="truncate font-mono text-lg font-semibold tracking-[-0.02em] text-foreground">
                {detailQuery.data.name}
              </h1>
            </div>

            <div className="flex flex-wrap items-center gap-2">
              {!isWorkstreamStatus(currentStatus) && (
                <span
                  title={t.unknownStatusHint}
                  className="inline-flex h-7 items-center rounded-full border border-status-warn/40 bg-status-warn/10 px-2.5 font-mono text-xs text-status-warn"
                >
                  {t.unknownStatus(currentStatus)}
                </span>
              )}
              <div
                role="radiogroup"
                aria-label={t.statusLabel}
                className="inline-flex items-center rounded-full border border-border/60 bg-surface/65 p-0.5"
              >
                {WORKSTREAM_STATUSES.map((st, idx) => {
                  const active = currentStatus === st;
                  return (
                    <button
                      key={st}
                      ref={(el) => {
                        statusRadioRefs.current[idx] = el;
                      }}
                      type="button"
                      role="radio"
                      aria-checked={active}
                      tabIndex={idx === activeStatusIndex ? 0 : -1}
                      disabled={setStatusMutation.isPending || isStaleDetail}
                      onClick={() => changeStatus(st)}
                      onKeyDown={(e) => handleStatusRadioKeyDown(e, idx)}
                      className={cn(
                        "pressable relative inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium transition-colors focus-visible:outline-2 focus-visible:outline-ring disabled:opacity-60",
                        active ? "text-foreground" : "text-muted-foreground hover:text-foreground",
                      )}
                    >
                      {active && (
                        <m.span
                          layoutId="workstream-status-pill"
                          transition={NAV_PILL_SPRING}
                          className="jade-pill-active absolute inset-0 rounded-full"
                        />
                      )}
                      <WorkstreamStatusIcon status={st} className="relative z-10 size-3.5" />
                      <span className="relative z-10">{t.statuses[st] ?? st}</span>
                    </button>
                  );
                })}
              </div>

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

          {setStatusMutation.isError && (
            <p role="alert" className="text-xs text-status-error">
              {setStatusMutation.error.message}
            </p>
          )}

          {displaySummary && <p className="text-sm leading-relaxed text-muted-foreground">{displaySummary}</p>}

          {detailQuery.data.referencedPages.length > 0 && (
            <div className="flex flex-wrap items-center gap-1.5 pt-0.5">
              <span className="mr-0.5 text-xs text-muted-foreground">{t.referencedPages}</span>
              {detailQuery.data.referencedPages.map((ref) => (
                <Link
                  key={ref.slug}
                  to={pagePath(ref.slug)}
                  className="pressable inline-flex h-7 max-w-full items-center gap-1.5 rounded-full border border-border/65 bg-surface/70 px-2.5 text-xs font-medium text-foreground/85 no-underline transition-colors hover:border-primary/45 hover:bg-card hover:text-foreground"
                >
                  <FileText className="size-3 shrink-0 text-muted-foreground" aria-hidden="true" />
                  <span className="truncate">{ref.title || ref.slug}</span>
                </Link>
              ))}
            </div>
          )}
        </header>

        <WorkstreamBodyView sections={bodySections} referencedSlugs={referencedSlugs} />
      </DetailSwap>
    </div>
  );

  return (
    <SplitPane
      list={list}
      detail={detail}
      detailScrollKey={activeName}
      mobileView={name ? "detail" : "list"}
      onMobileBack={() => void navigate(paths.workstreams)}
    />
  );
}
