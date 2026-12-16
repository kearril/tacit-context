import { useInfiniteQuery, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, RefreshCw } from "lucide-react";
import * as m from "motion/react-m";
import { Fragment, type KeyboardEvent, type ReactNode, useRef, useState } from "react";
import { api, call } from "@/api/client";
import { queryKeys, type ServiceLogDay } from "@/api/queries";
import { StatusDot } from "@/components/StatusIndicator";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Empty, EmptyHeader, EmptyTitle } from "@/components/ui/empty";
import { ScrollArea } from "@/components/ui/scroll-area";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { copy } from "@/copy";
import { dateKey, formatClock, formatDayHeading } from "@/lib/format";
import { NAV_PILL_SPRING } from "@/lib/motion";
import { cn } from "@/lib/utils";

const t = copy.settings.logs;
type LogFilter = "all" | "error";

const LOG_FILTERS: readonly { readonly value: LogFilter; readonly label: string }[] = [
  { value: "all", label: t.all },
  { value: "error", label: t.errorOnly },
];

// Matches standalone Unix/Windows absolute or home-relative file paths (not URLs or mid-word slashes).
const PATH_IN_LOG = /((?<=^|[\s("'`=])(?:~\/|\/[A-Za-z0-9._-]+\/|[A-Za-z]:\\)[^\s,;:)"']*[^\s,;:)"'.])/g;

function formatMessage(message: string): ReactNode {
  const parts = message.split(PATH_IN_LOG);
  if (parts.length === 1) {
    return message;
  }
  return parts.map((part, idx) =>
    idx % 2 === 1 ? (
      <code key={idx} className="rounded-md bg-muted/80 px-1.5 py-0.5 font-mono text-xs text-foreground">
        {part}
      </code>
    ) : (
      <Fragment key={idx}>{part}</Fragment>
    ),
  );
}

export function LogsSection({ warningCount = 0 }: { readonly warningCount?: number }) {
  const qc = useQueryClient();
  const [filter, setFilter] = useState<LogFilter>("all");
  const filterRefs = useRef<(HTMLButtonElement | null)[]>([]);
  const datesQuery = useQuery({
    queryKey: queryKeys.logs,
    queryFn: () => call(api.GET("/api/logs")),
    staleTime: 20_000,
  });

  const today = datesQuery.data?.today ?? dateKey(new Date());
  const dates = datesQuery.data?.dates ?? [];

  const logsQuery = useInfiniteQuery<ServiceLogDay | null, Error>({
    queryKey: queryKeys.serviceLogs(dates),
    queryFn: async ({ pageParam }) => {
      const idx = typeof pageParam === "number" ? pageParam : 0;
      const date = dates[idx];
      if (!date) {
        return null;
      }
      const day = await call(api.GET("/api/logs/{date}", { params: { path: { date } } }));
      return {
        ...day,
        entries: day.entries.filter((e) => e.level === "warning" || e.level === "error"),
      };
    },
    initialPageParam: 0,
    getNextPageParam: (_lastPage, _allPages, lastPageParam) => {
      const nextIdx = (typeof lastPageParam === "number" ? lastPageParam : 0) + 1;
      return nextIdx < dates.length ? nextIdx : undefined;
    },
    enabled: dates.length > 0,
    staleTime: 20_000,
  });

  const allDays = (logsQuery.data?.pages ?? []).filter(
    (day): day is ServiceLogDay => day !== null && day.entries.length > 0,
  );
  const shownDays =
    filter === "all"
      ? allDays
      : allDays
          .map((day) => ({ ...day, entries: day.entries.filter((e) => e.level === "error") }))
          .filter((day) => day.entries.length > 0);

  const isPending = datesQuery.isPending || (dates.length > 0 && logsQuery.isPending);
  const hasLoadedPages = (logsQuery.data?.pages.length ?? 0) > 0;
  const fatalError = datesQuery.error ?? (!hasLoadedPages ? logsQuery.error : null);
  const isFetching = datesQuery.isFetching || logsQuery.isFetching;

  function handleFilterKeyDown(event: KeyboardEvent<HTMLButtonElement>, currentIdx: number) {
    let nextIdx: number | null = null;
    if (event.key === "ArrowRight" || event.key === "ArrowDown") {
      nextIdx = (currentIdx + 1) % LOG_FILTERS.length;
    } else if (event.key === "ArrowLeft" || event.key === "ArrowUp") {
      nextIdx = (currentIdx - 1 + LOG_FILTERS.length) % LOG_FILTERS.length;
    } else if (event.key === "Home") {
      nextIdx = 0;
    } else if (event.key === "End") {
      nextIdx = LOG_FILTERS.length - 1;
    }
    if (nextIdx === null) {
      return;
    }
    event.preventDefault();
    const target = LOG_FILTERS[nextIdx];
    if (target) {
      setFilter(target.value);
      filterRefs.current[nextIdx]?.focus();
    }
  }

  return (
    <section id="logs" className="jade-glass flex flex-col gap-4 rounded-[26px] p-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex min-w-0 items-center gap-2">
          <h2 className="text-[15.5px] font-semibold tracking-[-0.015em] text-foreground">
            {copy.settings.sections.logs}
          </h2>
          {warningCount > 0 && (
            <span className="inline-flex h-5 min-w-5 items-center justify-center rounded-full bg-status-warn/16 px-1.5 font-mono text-[11px] font-semibold text-status-warn tabular-nums">
              {warningCount}
            </span>
          )}
        </div>

        <div className="flex items-center gap-2">
          <div
            role="radiogroup"
            aria-label={t.filterLabel}
            className="inline-flex items-center rounded-full border border-border/75 bg-muted/55 p-0.5"
          >
            {LOG_FILTERS.map((opt, idx) => {
              const active = filter === opt.value;
              return (
                <button
                  key={opt.value}
                  ref={(el) => {
                    filterRefs.current[idx] = el;
                  }}
                  type="button"
                  role="radio"
                  aria-checked={active}
                  tabIndex={active ? 0 : -1}
                  onKeyDown={(e) => handleFilterKeyDown(e, idx)}
                  onClick={() => setFilter(opt.value)}
                  className={cn(
                    "relative rounded-full px-3 py-1 text-xs font-medium whitespace-nowrap transition-colors focus-visible:outline-2 focus-visible:outline-ring",
                    active ? "text-foreground" : "text-muted-foreground hover:text-foreground",
                  )}
                >
                  {active && (
                    <m.span
                      layoutId="settings-log-filter-pill"
                      transition={NAV_PILL_SPRING}
                      aria-hidden="true"
                      className="jade-pill-active pointer-events-none absolute inset-0 rounded-full"
                    />
                  )}
                  <span className="relative z-10">{opt.label}</span>
                </button>
              );
            })}
          </div>

          <Button
            type="button"
            variant="outline"
            size="icon-sm"
            className="pressable rounded-full"
            aria-label={copy.common.refresh}
            disabled={isFetching}
            onClick={() => {
              void datesQuery.refetch();
              void logsQuery.refetch();
              void qc.invalidateQueries({ queryKey: queryKeys.todayWarnings });
            }}
          >
            {isFetching ? <Spinner /> : <RefreshCw className="size-3.5" />}
          </Button>
        </div>
      </div>

      {isPending ? (
        <div className="flex flex-col gap-2.5">
          <Skeleton className="h-11 w-full rounded-2xl" />
          <Skeleton className="h-11 w-full rounded-2xl" />
        </div>
      ) : fatalError ? (
        <Alert variant="destructive" className="rounded-2xl">
          <AlertTriangle />
          <AlertTitle className="flex items-center justify-between gap-2">
            <span>{copy.common.loadFailed(fatalError.message)}</span>
            <Button
              type="button"
              variant="outline"
              size="xs"
              className="rounded-full"
              onClick={() => {
                void datesQuery.refetch();
                void logsQuery.refetch();
              }}
            >
              {copy.common.retry}
            </Button>
          </AlertTitle>
        </Alert>
      ) : allDays.length === 0 ? (
        <Empty className="py-10">
          <EmptyHeader>
            <EmptyTitle className="text-sm">{t.empty}</EmptyTitle>
          </EmptyHeader>
        </Empty>
      ) : shownDays.length === 0 ? (
        <Empty className="py-10">
          <EmptyHeader>
            <EmptyTitle className="text-sm">{t.noErrors}</EmptyTitle>
          </EmptyHeader>
        </Empty>
      ) : (
        <ScrollArea viewportClassName="max-h-[420px]">
          <div className="flex flex-col gap-5 pr-2">
            {shownDays.map((day) => (
              <div key={day.date} className="flex flex-col gap-1.5">
                <div className="flex items-baseline gap-2">
                  <h3 className="text-xs font-semibold text-foreground">{formatDayHeading(day.date, today)}</h3>
                  <span className="font-mono text-[11px] text-muted-foreground tabular-nums">{day.date}</span>
                </div>
                <ul className="flex flex-col gap-1.5">
                  {day.entries.map((entry, idx) => (
                    <li key={`${day.date}-${idx}`} className="flex items-start gap-2.5 py-1.5">
                      <StatusDot
                        tone={entry.level === "error" ? "error" : "warn"}
                        size="sm"
                        className="mt-1.5 shrink-0"
                      />
                      <span className="sr-only">{entry.level === "error" ? t.levels.error : t.levels.warning}</span>
                      <span className="w-11 shrink-0 pt-0.5 font-mono text-xs text-muted-foreground tabular-nums">
                        {formatClock(entry.time)}
                      </span>
                      <span className="min-w-0 flex-1 text-[13px] leading-relaxed [overflow-wrap:anywhere] whitespace-pre-wrap text-foreground/90">
                        {formatMessage(entry.message)}
                      </span>
                    </li>
                  ))}
                </ul>
              </div>
            ))}
          </div>
        </ScrollArea>
      )}

      {!isPending && !fatalError && logsQuery.hasNextPage && (
        <div className="flex flex-col items-center gap-2 pt-1">
          {logsQuery.isFetchNextPageError && logsQuery.error && (
            <p className="text-xs text-status-error">{copy.common.loadFailed(logsQuery.error.message)}</p>
          )}
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="pressable rounded-full px-4"
            disabled={logsQuery.isFetchingNextPage}
            onClick={() => void logsQuery.fetchNextPage()}
          >
            {logsQuery.isFetchingNextPage && <Spinner data-icon="inline-start" />}
            {logsQuery.isFetchNextPageError ? copy.common.retry : t.loadOlder}
          </Button>
        </div>
      )}
    </section>
  );
}
