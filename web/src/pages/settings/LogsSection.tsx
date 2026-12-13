import { useInfiniteQuery, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertCircle, AlertTriangle, RefreshCw } from "lucide-react";
import { Fragment, type ReactNode, useState } from "react";
import { api, call } from "@/api/client";
import { queryKeys, type ServiceLogDay } from "@/api/queries";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Empty, EmptyHeader, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { copy } from "@/copy";
import { dateKey, formatClock, formatDayHeading } from "@/lib/format";

const t = copy.settings.logs;
type LogFilter = "all" | "error";

// Matches standalone Unix/Windows absolute or home-relative file paths (not URLs or mid-word slashes).
const PATH_IN_LOG = /((?<=^|[\s("'`=])(?:~\/|\/[A-Za-z0-9._-]+\/|[A-Za-z]:\\)[^\s,;:)"']*[^\s,;:)"'.])/g;

function formatMessage(message: string): ReactNode {
  const parts = message.split(PATH_IN_LOG);
  if (parts.length === 1) {
    return message;
  }
  return parts.map((part, idx) =>
    idx % 2 === 1 ? (
      <code key={idx} className="rounded bg-muted px-1 py-0.5 font-mono text-xs text-foreground">
        {part}
      </code>
    ) : (
      <Fragment key={idx}>{part}</Fragment>
    ),
  );
}

export function LogsSection() {
  const qc = useQueryClient();
  const [filter, setFilter] = useState<LogFilter>("all");
  const today = dateKey(new Date());

  const datesQuery = useQuery({
    queryKey: queryKeys.logs,
    queryFn: () => call(api.GET("/api/logs")),
    staleTime: 20_000,
  });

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
  const error = datesQuery.error ?? logsQuery.error;
  const isFetching = datesQuery.isFetching || logsQuery.isFetching;

  return (
    <div className="flex flex-col gap-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-muted-foreground">{t.lead}</p>
        <div className="flex items-center gap-2">
          <ToggleGroup
            aria-label={t.filterLabel}
            value={[filter]}
            onValueChange={(vals) => {
              const next = vals[0] as LogFilter | undefined;
              if (next) {
                setFilter(next);
              }
            }}
            size="sm"
            variant="outline"
          >
            <ToggleGroupItem value="all" className="text-xs">
              {t.all}
            </ToggleGroupItem>
            <ToggleGroupItem value="error" className="text-xs">
              {t.errorOnly}
            </ToggleGroupItem>
          </ToggleGroup>
          <Button
            variant="outline"
            size="icon-sm"
            aria-label={copy.common.refresh}
            disabled={isFetching}
            onClick={() => {
              void datesQuery.refetch();
              void logsQuery.refetch();
              void qc.invalidateQueries({ queryKey: queryKeys.todayWarnings });
            }}
          >
            {isFetching ? <Spinner /> : <RefreshCw />}
          </Button>
        </div>
      </div>

      {isPending ? (
        <div className="flex flex-col gap-2.5">
          <Skeleton className="h-12 w-full" />
          <Skeleton className="h-12 w-full" />
        </div>
      ) : error ? (
        <Alert variant="destructive">
          <AlertTriangle />
          <AlertTitle>{copy.common.loadFailed(error.message)}</AlertTitle>
        </Alert>
      ) : (
        <>
          {allDays.length === 0 ? (
            <Empty className="py-12">
              <EmptyHeader>
                <EmptyTitle>{t.empty}</EmptyTitle>
              </EmptyHeader>
            </Empty>
          ) : shownDays.length === 0 ? (
            <Empty className="py-12">
              <EmptyHeader>
                <EmptyTitle>{t.noErrors}</EmptyTitle>
              </EmptyHeader>
            </Empty>
          ) : (
            <div className="flex flex-col gap-6">
              {shownDays.map((day) => (
                <section key={day.date} className="flex flex-col gap-2">
                  <div className="flex items-baseline gap-2">
                    <h3 className="text-sm font-semibold">{formatDayHeading(day.date, today)}</h3>
                    <span className="font-mono text-xs text-muted-foreground tabular-nums">{day.date}</span>
                  </div>
                  <ul className="divide-y divide-border rounded-lg border border-border bg-surface/40">
                    {day.entries.map((entry, idx) => (
                      <li key={`${day.date}-${idx}`} className="flex items-start gap-3 px-3.5 py-2.5">
                        {entry.level === "error" ? (
                          <AlertCircle
                            aria-label={t.levels.error}
                            className="mt-0.5 size-4 shrink-0 text-status-error"
                          />
                        ) : (
                          <AlertTriangle
                            aria-label={t.levels.warning}
                            className="mt-0.5 size-4 shrink-0 text-status-warn"
                          />
                        )}
                        <span className="w-11 shrink-0 pt-0.5 font-mono text-xs text-muted-foreground tabular-nums">
                          {formatClock(entry.time)}
                        </span>
                        <span className="min-w-0 flex-1 text-[13.5px] leading-relaxed [overflow-wrap:anywhere] whitespace-pre-wrap text-foreground/90">
                          {formatMessage(entry.message)}
                        </span>
                      </li>
                    ))}
                  </ul>
                </section>
              ))}
            </div>
          )}

          {logsQuery.hasNextPage && (
            <div className="flex justify-center pt-1">
              <Button
                variant="outline"
                size="sm"
                disabled={logsQuery.isFetchingNextPage}
                onClick={() => void logsQuery.fetchNextPage()}
              >
                {logsQuery.isFetchingNextPage && <Spinner data-icon="inline-start" />}
                {t.loadOlder}
              </Button>
            </div>
          )}
        </>
      )}
    </div>
  );
}
