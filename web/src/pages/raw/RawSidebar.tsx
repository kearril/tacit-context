import { AlertTriangle, Monitor, RotateCcw, Search, X } from "lucide-react";
import * as m from "motion/react-m";
import type { RefObject } from "react";
import { Link } from "react-router";
import type { components } from "@/api/schema";
import { ClientIcon } from "@/components/ClientIcon";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { clientDisplayName, copy } from "@/copy";
import { formatShortDate } from "@/lib/format";
import { NAV_PILL_SPRING } from "@/lib/motion";
import { rawSessionPath } from "@/lib/routes";
import { cn } from "@/lib/utils";

type RawItem = components["schemas"]["RawItem"];

const t = copy.raw;

export function RawFilterHeader({
  searchInputRef,
  filterText,
  onFilterTextChange,
  onClearSearch,
  clients,
  machines,
  selectedClients,
  effectiveMachines,
  hasAnyFilter,
  onClearAllFilters,
  onToggleClient,
  onToggleMachine,
  hasData,
  filteredCount,
  totalCount,
}: {
  readonly searchInputRef: RefObject<HTMLInputElement | null>;
  readonly filterText: string;
  readonly onFilterTextChange: (value: string) => void;
  readonly onClearSearch: () => void;
  readonly clients: readonly string[];
  readonly machines: readonly string[];
  readonly selectedClients: ReadonlySet<string>;
  readonly effectiveMachines: ReadonlySet<string>;
  readonly hasAnyFilter: boolean;
  readonly onClearAllFilters: () => void;
  readonly onToggleClient: (client: string) => void;
  readonly onToggleMachine: (machine: string) => void;
  readonly hasData: boolean;
  readonly filteredCount: number;
  readonly totalCount: number;
}) {
  return (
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
          onChange={(e) => onFilterTextChange(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Escape" && filterText) {
              e.preventDefault();
              onFilterTextChange("");
            }
          }}
          className="h-8.5 w-full rounded-full border border-border/60 bg-surface/65 pr-8 pl-8.5 text-[13px] text-foreground transition-colors outline-none placeholder:text-muted-foreground/75 focus:border-primary/45 focus:bg-card focus-visible:ring-2 focus-visible:ring-ring/35"
        />
        {filterText && (
          <button
            type="button"
            aria-label={t.clearSearch}
            onClick={onClearSearch}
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
                      onClick={onClearAllFilters}
                      className="pressable inline-flex items-center gap-1 rounded-full px-1.5 py-0.5 text-[11px] font-medium text-muted-foreground transition-colors hover:bg-muted/65 hover:text-foreground"
                    >
                      <RotateCcw className="size-2.5" aria-hidden="true" />
                      <span>{t.clearFilters}</span>
                    </button>
                  )}
                  {hasData && (
                    <span className="font-mono text-[11px] text-muted-foreground/75 tabular-nums">
                      {hasAnyFilter ? `${filteredCount}/${totalCount}` : totalCount}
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
                      onClick={() => onToggleClient(client)}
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
                      onClick={() => onToggleMachine(machine)}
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
}

export function RawSessionList({
  isPending,
  error,
  onRetry,
  allSessionsCount,
  filteredCount,
  visibleSessions,
  activeId,
  searchParams,
  hasAnyFilter,
  onClearAllFilters,
  hasMoreSessions,
  loadMoreListRef,
}: {
  readonly isPending: boolean;
  readonly error: Error | null;
  readonly onRetry: () => void;
  readonly allSessionsCount: number;
  readonly filteredCount: number;
  readonly visibleSessions: readonly RawItem[];
  readonly activeId: string | null;
  readonly searchParams: URLSearchParams;
  readonly hasAnyFilter: boolean;
  readonly onClearAllFilters: () => void;
  readonly hasMoreSessions: boolean;
  readonly loadMoreListRef: RefObject<HTMLDivElement | null>;
}) {
  if (isPending) {
    return (
      <div className="flex flex-col gap-2 p-3">
        <Skeleton className="h-16 w-full rounded-2xl" />
        <Skeleton className="h-16 w-full rounded-2xl" />
        <Skeleton className="h-16 w-full rounded-2xl" />
      </div>
    );
  }
  if (error) {
    return (
      <div className="p-3">
        <Alert variant="destructive">
          <AlertTriangle />
          <AlertTitle className="flex items-center justify-between gap-2">
            <span>{copy.common.loadFailed(error.message)}</span>
            <Button type="button" variant="outline" size="xs" onClick={onRetry}>
              {copy.common.retry}
            </Button>
          </AlertTitle>
        </Alert>
      </div>
    );
  }
  if (filteredCount === 0) {
    return (
      <div className="flex flex-col items-center gap-2.5 px-4 py-8 text-center">
        <p className="text-xs text-muted-foreground">{allSessionsCount === 0 ? t.empty : t.emptyFiltered}</p>
        {hasAnyFilter && (
          <Button type="button" variant="outline" size="sm" onClick={onClearAllFilters}>
            <RotateCcw data-icon="inline-start" />
            {t.clearFilters}
          </Button>
        )}
      </div>
    );
  }

  return (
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
}
