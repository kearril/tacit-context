import { FileText } from "lucide-react";
import { type FocusEvent, type PointerEvent, useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router";
import type { components } from "@/api/schema";
import { ClientIcon } from "@/components/ClientIcon";
import { Popover, PopoverContent, PopoverDescription, PopoverHeader, PopoverTitle } from "@/components/ui/popover";
import { ScrollArea } from "@/components/ui/scroll-area";
import { Tooltip, TooltipContent } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { dateKey, normalizeDayKey, shiftDateKey } from "@/lib/format";
import { pagePath, rawSessionPath } from "@/lib/routes";
import { cn } from "@/lib/utils";

type RawItem = components["schemas"]["RawItem"];
type PageItem = components["schemas"]["PageItem"];

interface DayBucket {
  readonly date: string;
  readonly sessions: RawItem[];
  readonly pages: PageItem[];
  entries: number;
}

interface SelectedCell {
  readonly date: string;
  readonly anchor: HTMLButtonElement;
}

const WEEKS = 26;
const HOVER_DELAY_MS = 220;

const d = copy.overview.dashboard;

function dayMetric(bucket: DayBucket | undefined): number {
  if (!bucket) return 0;
  return bucket.sessions.length + bucket.pages.length;
}

function heatLevel(count: number, maxCount: number): 0 | 1 | 2 | 3 | 4 {
  if (count <= 0) return 0;
  if (maxCount <= 4) {
    if (count === 1) return 1;
    if (count === 2) return 2;
    if (count === 3) return 3;
    return 4;
  }
  const ratio = count / maxCount;
  if (ratio <= 0.25) return 1;
  if (ratio <= 0.5) return 2;
  if (ratio <= 0.75) return 3;
  return 4;
}

const HEAT_BG: Record<0 | 1 | 2 | 3 | 4, string> = {
  0: "var(--heat-0)",
  1: "var(--heat-1)",
  2: "var(--heat-2)",
  3: "var(--heat-3)",
  4: "var(--heat-4)",
};

export function ActivityHeatmap({
  sessions,
  pages,
}: {
  readonly sessions: readonly RawItem[];
  readonly pages: readonly PageItem[];
}) {
  const [selected, setSelected] = useState<SelectedCell | null>(null);
  const [hovered, setHovered] = useState<SelectedCell | null>(null);
  const [tooltipOpen, setTooltipOpen] = useState(false);
  const hoverTimerRef = useRef<number | null>(null);
  const scrollRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    const el = scrollRef.current;
    if (el && el.scrollWidth > el.clientWidth) {
      el.scrollLeft = el.scrollWidth;
    }
  }, []);

  const clearHoverTimer = () => {
    if (hoverTimerRef.current !== null) {
      window.clearTimeout(hoverTimerRef.current);
      hoverTimerRef.current = null;
    }
  };

  useEffect(() => clearHoverTimer, []);

  const { gridWeeks, monthMarkers, buckets, stats, maxCount, todayKey } = useMemo(() => {
    const now = new Date();
    const today = dateKey(now);
    // Align grid so Monday is row 0 and Sunday is row 6; the last column ends on the current week's Sunday.
    const jsDay = now.getDay();
    const mondayOffset = (jsDay + 6) % 7;
    const currentWeekMonday = shiftDateKey(today, -mondayOffset);
    const startMonday = shiftDateKey(currentWeekMonday, -(WEEKS - 1) * 7);

    const map = new Map<string, DayBucket>();
    const ensure = (key: string): DayBucket => {
      let existing = map.get(key);
      if (!existing) {
        existing = { date: key, sessions: [], pages: [], entries: 0 };
        map.set(key, existing);
      }
      return existing;
    };

    for (const s of sessions) {
      const k = normalizeDayKey(s.ended ?? s.started);
      if (!k || k < startMonday || k > today) continue;
      const bucket = ensure(k);
      bucket.sessions.push(s);
      bucket.entries += s.entries;
    }

    for (const p of pages) {
      const k = normalizeDayKey(p.updated);
      if (!k || k < startMonday || k > today) continue;
      const bucket = ensure(k);
      bucket.pages.push(p);
    }

    const weeks: { readonly date: string; readonly future: boolean }[][] = [];
    const markers: { readonly col: number; readonly label: string }[] = [];
    let lastMonth = -1;

    for (let w = 0; w < WEEKS; w++) {
      const col: { readonly date: string; readonly future: boolean }[] = [];
      for (let row = 0; row < 7; row++) {
        const key = shiftDateKey(startMonday, w * 7 + row);
        col.push({ date: key, future: key > today });
        if (row === 0) {
          const monthIdx = Number(key.slice(5, 7)) - 1;
          const dayOfMonth = Number(key.slice(8, 10));
          if (monthIdx !== lastMonth) {
            // Avoid cramming a month label on column 0 if only a couple days of that month appear before the next month starts.
            const skipEdgeCol0 = w === 0 && dayOfMonth > 23;
            const prevCol = markers[markers.length - 1]?.col ?? -4;
            if (!skipEdgeCol0 && w - prevCol >= 2) {
              markers.push({ col: w, label: d.monthLabels[monthIdx] ?? "" });
            }
            lastMonth = monthIdx;
          }
        }
      }
      weeks.push(col);
    }

    let activeDays = 0;
    let totalCount = 0;
    let peak = 0;
    for (const col of weeks) {
      for (const cell of col) {
        if (cell.future) continue;
        const count = dayMetric(map.get(cell.date));
        if (count > 0) {
          activeDays += 1;
          totalCount += count;
          if (count > peak) peak = count;
        }
      }
    }

    let streak = 0;
    let cursor = dayMetric(map.get(today)) > 0 ? today : shiftDateKey(today, -1);
    while (cursor >= startMonday && dayMetric(map.get(cursor)) > 0) {
      streak += 1;
      cursor = shiftDateKey(cursor, -1);
    }

    return {
      gridWeeks: weeks,
      monthMarkers: markers,
      buckets: map,
      stats: { activeDays, totalCount, streak },
      maxCount: peak,
      todayKey: today,
    };
  }, [sessions, pages]);

  const selectedDate = selected?.date ?? null;
  const selectedBucket = selectedDate ? (buckets.get(selectedDate) ?? null) : null;
  const hoveredDate = hovered?.date ?? null;
  const hoveredBucket = hoveredDate ? (buckets.get(hoveredDate) ?? null) : null;
  const hoveredCount = dayMetric(hoveredBucket ?? undefined);

  const monthMarkerByCol = useMemo(() => {
    const map = new Map<number, string>();
    for (const marker of monthMarkers) map.set(marker.col, marker.label);
    return map;
  }, [monthMarkers]);

  function handleGridPointerOver(event: PointerEvent<HTMLDivElement>) {
    if (event.pointerType === "touch") return;
    const button =
      event.target instanceof Element ? event.target.closest<HTMLButtonElement>("button[data-date]") : null;
    if (!button) return;
    const date = button.dataset.date;
    if (!date || date === selectedDate) {
      clearHoverTimer();
      setTooltipOpen(false);
      return;
    }
    if (tooltipOpen && hovered?.date === date) return;
    clearHoverTimer();
    if (tooltipOpen) {
      setHovered({ date, anchor: button });
      return;
    }
    hoverTimerRef.current = window.setTimeout(() => {
      hoverTimerRef.current = null;
      setHovered({ date, anchor: button });
      setTooltipOpen(true);
    }, HOVER_DELAY_MS);
  }

  function handleGridPointerLeave() {
    clearHoverTimer();
    setTooltipOpen(false);
  }

  function handleGridFocus(event: FocusEvent<HTMLDivElement>) {
    const button =
      event.target instanceof Element ? event.target.closest<HTMLButtonElement>("button[data-date]") : null;
    if (!button) return;
    const date = button.dataset.date;
    if (!date || date === selectedDate) return;
    clearHoverTimer();
    setHovered({ date, anchor: button });
    setTooltipOpen(true);
  }

  function handleGridBlur(event: FocusEvent<HTMLDivElement>) {
    const next = event.relatedTarget;
    if (next instanceof Node && event.currentTarget.contains(next)) return;
    clearHoverTimer();
    setTooltipOpen(false);
  }

  const selectedSummary = useMemo(() => {
    if (!selectedBucket) return d.heatmapNoActivity;
    const parts: string[] = [];
    if (selectedBucket.sessions.length > 0) {
      parts.push(d.heatmapDayRaw(selectedBucket.sessions.length, selectedBucket.entries));
    }
    if (selectedBucket.pages.length > 0) {
      parts.push(d.heatmapDayPages(selectedBucket.pages.length));
    }
    return parts.length > 0 ? parts.join(" · ") : d.heatmapNoActivity;
  }, [selectedBucket]);

  return (
    <section
      aria-label={d.heatmapLabel}
      className="panel-surface flex min-w-0 flex-col justify-between gap-2.5 rounded-2xl p-4"
    >
      {/* Header: Title + concise activity stats */}
      <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1">
        <h2 className="text-[14px] font-semibold tracking-[-0.015em] text-foreground">{d.heatmapTitle}</h2>
        <div className="flex flex-wrap items-center gap-1.5 text-[11.5px] text-muted-foreground tabular-nums">
          <span>{d.heatmapActiveDays(stats.activeDays)}</span>
          <span aria-hidden="true" className="text-border">
            ·
          </span>
          <span>{d.heatmapTotalCount(stats.totalCount)}</span>
          {stats.streak > 0 && (
            <>
              <span aria-hidden="true" className="text-border">
                ·
              </span>
              <span className="font-medium text-foreground/80">{d.heatmapStreak(stats.streak)}</span>
            </>
          )}
        </div>
      </div>

      {/* Fixed-size GitHub-proportioned matrix (14px cells, 3px gap, 26 weeks); scrolls horizontally on narrow screens */}
      <div
        ref={scrollRef}
        tabIndex={0}
        role="region"
        aria-label={d.heatmapGridLabel}
        className="-mx-1 overflow-x-auto px-1 py-0.5 focus-visible:outline-2 focus-visible:outline-ring"
      >
        <div className="flex w-max flex-col gap-1">
          {/* Month axis */}
          <div className="flex gap-[3px]">
            {Array.from({ length: WEEKS }, (_, colIdx) => (
              <span
                key={colIdx}
                className="w-[14px] overflow-visible text-[10.5px] leading-4 whitespace-nowrap text-muted-foreground"
              >
                {monthMarkerByCol.get(colIdx) ?? ""}
              </span>
            ))}
          </div>

          {/* 26×7 fixed 14px cells with single delegated tooltip */}
          <div
            className="flex gap-[3px]"
            onPointerOver={handleGridPointerOver}
            onPointerLeave={handleGridPointerLeave}
            onFocus={handleGridFocus}
            onBlur={handleGridBlur}
          >
            {gridWeeks.map((col, colIdx) => (
              <div key={colIdx} className="flex flex-col gap-[3px]">
                {col.map((cell) => {
                  if (cell.future) {
                    return <span key={cell.date} aria-hidden="true" className="size-[14px]" />;
                  }
                  const bucket = buckets.get(cell.date);
                  const count = dayMetric(bucket);
                  const level = heatLevel(count, maxCount);
                  const isSelected = selectedDate === cell.date;
                  const isToday = cell.date === todayKey;

                  return (
                    <button
                      key={cell.date}
                      type="button"
                      data-date={cell.date}
                      aria-label={`${cell.date} · ${count}`}
                      aria-expanded={isSelected}
                      aria-haspopup="dialog"
                      onClick={(event) => {
                        const target = event.currentTarget;
                        clearHoverTimer();
                        setTooltipOpen(false);
                        setSelected((cur) => (cur?.date === cell.date ? null : { date: cell.date, anchor: target }));
                      }}
                      style={{ backgroundColor: HEAT_BG[level] }}
                      className={cn(
                        "size-[14px] rounded-[3px] transition-[transform,box-shadow] duration-150 ease-[var(--ease-ui)] focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none",
                        count > 0 && "hover:scale-120",
                        isToday && !isSelected && "ring-1 ring-foreground/40",
                        isSelected && "ring-1.5 scale-120 ring-primary ring-offset-1 ring-offset-card",
                      )}
                    />
                  );
                })}
              </div>
            ))}
          </div>
        </div>
      </div>

      {/* Single shared hover/focus tooltip for all heatmap cells */}
      <Tooltip open={tooltipOpen && hovered !== null && hoveredDate !== selectedDate}>
        <TooltipContent anchor={hovered?.anchor ?? null} variant="card" side="top">
          {hoveredDate && (
            <div className="flex flex-col gap-0.5">
              <span className="font-mono text-[11px] font-semibold text-foreground">{hoveredDate}</span>
              {hoveredCount === 0 ? (
                <span className="text-[11px] text-muted-foreground">{d.heatmapNoActivity}</span>
              ) : (
                <>
                  {hoveredBucket && hoveredBucket.sessions.length > 0 && (
                    <span className="text-[11px] text-muted-foreground">
                      {d.heatmapDayRaw(hoveredBucket.sessions.length, hoveredBucket.entries)}
                    </span>
                  )}
                  {hoveredBucket && hoveredBucket.pages.length > 0 && (
                    <span className="text-[11px] text-muted-foreground">
                      {d.heatmapDayPages(hoveredBucket.pages.length)}
                    </span>
                  )}
                </>
              )}
            </div>
          )}
        </TooltipContent>
      </Tooltip>

      {/* Footer legend */}
      <div className="flex items-center justify-between gap-2 text-[11px] text-muted-foreground">
        <span className="font-mono text-[10.5px] tabular-nums">{`${gridWeeks[0]?.[0]?.date ?? ""} – ${todayKey}`}</span>
        <div className="flex items-center gap-1">
          <span>{d.heatmapLess}</span>
          {([0, 1, 2, 3, 4] as const).map((lv) => (
            <span
              key={lv}
              aria-hidden="true"
              style={{ backgroundColor: HEAT_BG[lv] }}
              className="size-[10px] rounded-[2px]"
            />
          ))}
          <span>{d.heatmapMore}</span>
        </div>
      </div>

      {/* Floating day drill-down popover anchored to the clicked cell */}
      <Popover
        open={selected !== null}
        onOpenChange={(open, eventDetails) => {
          if (!open) {
            if (
              eventDetails.reason === "outside-press" &&
              eventDetails.event.target instanceof Node &&
              selected?.anchor.contains(eventDetails.event.target)
            ) {
              eventDetails.cancel();
              return;
            }
            setSelected(null);
          }
        }}
      >
        <PopoverContent
          anchor={selected?.anchor ?? null}
          side="bottom"
          sideOffset={10}
          initialFocus={false}
          closeLabel={copy.common.close}
        >
          {selectedDate && (
            <div className="flex flex-col gap-2.5">
              <PopoverHeader>
                <PopoverTitle className="font-mono text-[12.5px]">{selectedDate}</PopoverTitle>
                <PopoverDescription>{selectedSummary}</PopoverDescription>
              </PopoverHeader>

              {!selectedBucket || (selectedBucket.sessions.length === 0 && selectedBucket.pages.length === 0) ? (
                <p className="text-xs text-muted-foreground">{d.heatmapDayEmpty}</p>
              ) : (
                <ScrollArea className="-mr-2" viewportClassName="max-h-[240px] pr-2">
                  <ul className="flex flex-col gap-1">
                    {selectedBucket.sessions.map((s) => (
                      <li key={s.id}>
                        <Link
                          to={rawSessionPath(s.id)}
                          onClick={() => setSelected(null)}
                          className="pressable flex items-center gap-2 rounded-lg border border-border/60 bg-surface/75 px-2.5 py-1.5 text-xs no-underline transition-colors hover:border-border hover:bg-muted/70"
                        >
                          <ClientIcon client={s.client} className="size-3.5 shrink-0 text-muted-foreground" />
                          <span className="min-w-0 flex-1 truncate font-medium text-foreground">{s.title || s.id}</span>
                          <span className="shrink-0 font-mono text-[10.5px] text-muted-foreground tabular-nums">
                            {clientDisplayName(s.client)} · {d.rawEntries(s.entries)}
                          </span>
                        </Link>
                      </li>
                    ))}
                    {selectedBucket.pages.map((p) => (
                      <li key={p.slug}>
                        <Link
                          to={pagePath(p.slug)}
                          onClick={() => setSelected(null)}
                          className="pressable flex items-center gap-2 rounded-lg border border-border/60 bg-surface/75 px-2.5 py-1.5 text-xs no-underline transition-colors hover:border-border hover:bg-muted/70"
                        >
                          <FileText className="size-3.5 shrink-0 text-muted-foreground" aria-hidden="true" />
                          <span className="min-w-0 flex-1 truncate font-medium text-foreground">
                            {p.title || p.slug}
                          </span>
                          <span className="shrink-0 font-mono text-[10.5px] text-muted-foreground">Page</span>
                        </Link>
                      </li>
                    ))}
                  </ul>
                </ScrollArea>
              )}
            </div>
          )}
        </PopoverContent>
      </Popover>
    </section>
  );
}
