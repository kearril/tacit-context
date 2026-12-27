import NumberFlow from "@number-flow/react";
import { ChevronRight } from "lucide-react";
import { AnimatePresence } from "motion/react";
import * as m from "motion/react-m";
import { useMemo, useState } from "react";
import { useNavigate } from "react-router";
import type { components } from "@/api/schema";
import { ClientIcon } from "@/components/ClientIcon";
import { TooltipHint } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { NAV_PILL_SPRING, VIEW_SWAP_ENTER } from "@/lib/motion";
import { paths } from "@/lib/routes";
import { usePrefersReducedMotion } from "@/lib/theme";
import { cn } from "@/lib/utils";
import { NUMBER_PLUGINS, NUMBER_SPIN_TIMING, NUMBER_TRANSFORM_TIMING } from "./chart-theme";

type RawItem = components["schemas"]["RawItem"];

const d = copy.overview.dashboard;

const CHART_COLORS = [
  "var(--chart-1)",
  "var(--chart-2)",
  "var(--chart-3)",
  "var(--chart-4)",
  "var(--chart-5)",
] as const;

const MAX_VISIBLE_SLOTS = 5;
const SEG_CLASS =
  "min-w-[6px] flex-1 origin-left rounded-[5px] shadow-[inset_0_1px_0_oklch(1_0_0/0.22)] transition-transform duration-150 ease-[var(--ease-ui)] motion-reduce:transform-none";

type BreakdownTab = "project" | "client" | "machine";

interface BreakdownSubItem {
  readonly key: string;
  readonly label: string;
  readonly sessions: number;
}

interface BreakdownItem {
  readonly key: string;
  readonly label: string;
  readonly sessions: number;
  readonly entries: number;
  readonly share: number;
  readonly color: string;
  readonly children?: readonly BreakdownSubItem[];
}

interface BreakdownResult {
  readonly items: readonly BreakdownItem[];
  readonly totalSessions: number;
  readonly totalEntries: number;
  readonly untaggedSessions: number;
}

function buildBreakdown(
  sessions: readonly RawItem[],
  getKey: (s: RawItem) => string | null,
  getLabel: (key: string) => string,
): BreakdownResult {
  const buckets = new Map<string, { sessions: number; entries: number }>();
  let totalSessions = 0;
  let totalEntries = 0;
  let untaggedSessions = 0;

  for (const s of sessions) {
    const k = getKey(s);
    if (!k) {
      untaggedSessions += 1;
      continue;
    }
    totalSessions += 1;
    totalEntries += s.entries;
    const prev = buckets.get(k);
    if (prev) {
      prev.sessions += 1;
      prev.entries += s.entries;
    } else {
      buckets.set(k, { sessions: 1, entries: s.entries });
    }
  }

  if (totalSessions === 0) {
    return { items: [], totalSessions: 0, totalEntries: 0, untaggedSessions };
  }

  const sorted = [...buckets.entries()].sort(
    (a, b) => b[1].sessions - a[1].sessions || b[1].entries - a[1].entries || a[0].localeCompare(b[0]),
  );

  // Fold tail into "Other" when exceeding MAX_VISIBLE_SLOTS so each slot maps 1:1 to --chart-1..5
  const shouldFold = sorted.length > MAX_VISIBLE_SLOTS;
  const visibleCount = shouldFold ? MAX_VISIBLE_SLOTS - 1 : sorted.length;
  const top = sorted.slice(0, visibleCount);
  const rest = shouldFold ? sorted.slice(visibleCount) : [];

  const items: BreakdownItem[] = top.map(([key, bucket], idx) => ({
    key,
    label: getLabel(key),
    sessions: bucket.sessions,
    entries: bucket.entries,
    share: bucket.sessions / totalSessions,
    color: CHART_COLORS[idx % CHART_COLORS.length],
  }));

  if (rest.length > 0) {
    const restSessions = rest.reduce((acc, [, bucket]) => acc + bucket.sessions, 0);
    const restEntries = rest.reduce((acc, [, bucket]) => acc + bucket.entries, 0);
    items.push({
      key: "__other__",
      label: d.breakdownOther(rest.length),
      sessions: restSessions,
      entries: restEntries,
      share: restSessions / totalSessions,
      color: CHART_COLORS[4],
      children: rest.map(([key, bucket]) => ({
        key,
        label: getLabel(key),
        sessions: bucket.sessions,
      })),
    });
  }

  return { items, totalSessions, totalEntries, untaggedSessions };
}

function OtherChildrenTooltip({ item, tab }: { readonly item: BreakdownItem; readonly tab: BreakdownTab }) {
  const children = item.children ?? [];
  const hiddenCount = children.length > 5 ? children.length - 5 : 0;
  return (
    <div className="flex w-[220px] max-w-full flex-col gap-1.5 text-xs">
      <div className="flex items-center justify-between gap-3 font-medium text-foreground">
        <span>{item.label}</span>
        <span className="font-mono text-[11px] text-muted-foreground tabular-nums">
          {Math.round(item.share * 100)}%
        </span>
      </div>
      <div className="flex flex-col gap-1 border-t border-border/55 pt-1.5 text-[11px]">
        {children.slice(0, 5).map((child) => (
          <div key={child.key} className="flex items-center justify-between gap-3 text-muted-foreground">
            <span className="inline-flex min-w-0 items-center gap-1.5">
              {tab === "client" && <ClientIcon client={child.key} className="size-3 shrink-0" />}
              <span className="truncate">{child.label}</span>
            </span>
            <span className="shrink-0 font-mono text-foreground/85 tabular-nums">
              {d.breakdownSessionsUnit(child.sessions)}
            </span>
          </div>
        ))}
        {hiddenCount > 0 && (
          <span className="text-[10.5px] text-muted-foreground/80">{d.breakdownMoreHidden(hiddenCount)}</span>
        )}
      </div>
    </div>
  );
}

export function MemoryBreakdownChart({
  sessions,
  showValues,
  animateOnMount = true,
}: {
  readonly sessions: readonly RawItem[];
  readonly showValues: boolean;
  readonly animateOnMount?: boolean;
}) {
  const navigate = useNavigate();
  const [tab, setTab] = useState<BreakdownTab>("project");
  const [interacted, setInteracted] = useState(false);
  const [hoveredKey, setHoveredKey] = useState<string | null>(null);
  const prefersReducedMotion = usePrefersReducedMotion();
  const shouldAnimate = !prefersReducedMotion && (animateOnMount || interacted);

  const projectData = useMemo(
    () =>
      buildBreakdown(
        sessions,
        (s) => s.project?.trim() || null,
        (k) => k,
      ),
    [sessions],
  );

  const clientData = useMemo(
    () =>
      buildBreakdown(
        sessions,
        (s) => s.client || null,
        (k) => clientDisplayName(k),
      ),
    [sessions],
  );

  const machineData = useMemo(
    () =>
      buildBreakdown(
        sessions,
        (s) => s.machine || null,
        (k) => k,
      ),
    [sessions],
  );

  const hasMultipleMachines = machineData.items.length > 1;
  const effectiveTab: BreakdownTab = tab === "machine" && !hasMultipleMachines ? "project" : tab;
  const tabs = useMemo(
    () =>
      hasMultipleMachines
        ? ([
            { id: "project", label: d.breakdownTabProject },
            { id: "client", label: d.breakdownTabClient },
            { id: "machine", label: d.breakdownTabMachine },
          ] as const)
        : ([
            { id: "project", label: d.breakdownTabProject },
            { id: "client", label: d.breakdownTabClient },
          ] as const),
    [hasMultipleMachines],
  );

  const activeData = effectiveTab === "project" ? projectData : effectiveTab === "client" ? clientData : machineData;
  const activeItem = hoveredKey ? (activeData.items.find((item) => item.key === hoveredKey) ?? null) : null;

  const summaryLabel = activeItem
    ? activeItem.label
    : effectiveTab === "project" && activeData.untaggedSessions > 0
      ? d.breakdownProjectTagged
      : d.breakdownAllLabel;
  const summarySessions = activeItem ? activeItem.sessions : activeData.totalSessions;
  const summaryEntries = activeItem ? activeItem.entries : activeData.totalEntries;
  const summaryPct = activeItem ? Math.round(activeItem.share * 100) : null;
  const isSummaryClient = activeItem !== null && effectiveTab === "client" && activeItem.key !== "__other__";

  function handlePointerHover(pointerType: string, key: string) {
    if (pointerType === "touch") return;
    setHoveredKey(key);
  }

  return (
    <section
      aria-label={d.breakdownLabel}
      className="panel-surface flex h-full min-w-0 flex-col justify-between gap-3 rounded-2xl p-4"
    >
      {/* Header + adaptive tab list */}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-[14px] font-semibold tracking-[-0.015em] text-foreground">{d.breakdownTitle}</h2>

        <div
          role="tablist"
          aria-label={d.breakdownTitle}
          className="inline-flex items-center rounded-lg border border-border/75 bg-surface p-0.5"
        >
          {tabs.map((item) => {
            const active = effectiveTab === item.id;
            return (
              <button
                key={item.id}
                type="button"
                role="tab"
                aria-selected={active}
                onClick={() => {
                  setInteracted(true);
                  setTab(item.id);
                  setHoveredKey(null);
                }}
                className={cn(
                  "relative rounded-md px-2 py-0.5 text-[11.5px] font-medium transition-colors",
                  active ? "text-foreground" : "text-muted-foreground hover:text-foreground",
                )}
              >
                {active && (
                  <m.span
                    layoutId="breakdown-tab-pill"
                    transition={NAV_PILL_SPRING}
                    className="jade-pill-active absolute inset-0 rounded-md"
                  />
                )}
                <span className="relative z-10">{item.label}</span>
              </button>
            );
          })}
        </div>
      </div>

      {/* Body */}
      {sessions.length === 0 ? (
        <div className="flex min-h-[220px] flex-1 items-center justify-center text-xs text-muted-foreground">
          {d.breakdownEmpty}
        </div>
      ) : activeData.items.length === 0 ? (
        <div className="flex min-h-[220px] flex-1 items-center justify-center text-xs text-muted-foreground">
          {d.breakdownProjectEmpty}
        </div>
      ) : (
        <AnimatePresence mode="wait" initial={false}>
          <m.div
            key={effectiveTab}
            initial={shouldAnimate ? { opacity: 0, y: 4 } : false}
            animate={{ opacity: 1, y: 0 }}
            exit={{ opacity: 0, transition: { duration: 0.1, ease: VIEW_SWAP_ENTER.ease } }}
            transition={{ duration: shouldAnimate ? 0.16 : 0, ease: VIEW_SWAP_ENTER.ease }}
            onPointerLeave={() => setHoveredKey(null)}
            className="flex min-h-[238px] flex-1 flex-col gap-3 border-t border-border/55 pt-3"
          >
            {/* Dynamic summary strip mirroring hovered segment/row */}
            <div className="flex items-baseline justify-between gap-3">
              <div className="flex min-w-0 items-center gap-2">
                {activeItem ? (
                  isSummaryClient ? (
                    <ClientIcon client={activeItem.key} className="size-3.5 shrink-0" />
                  ) : (
                    <span
                      className="size-2 shrink-0 rounded-full"
                      style={{ backgroundColor: activeItem.color }}
                      aria-hidden="true"
                    />
                  )
                ) : null}
                <span
                  className={cn(
                    "truncate text-[12.5px] font-medium",
                    activeItem ? "text-foreground" : "text-muted-foreground",
                    activeItem && effectiveTab === "machine" && "font-mono text-[12px]",
                  )}
                >
                  {summaryLabel}
                </span>
              </div>

              <div className="flex shrink-0 items-baseline gap-1.5 font-mono tabular-nums">
                <span className="text-[19px] leading-none font-semibold tracking-[-0.025em] text-foreground">
                  <NumberFlow
                    value={showValues ? summarySessions : 0}
                    plugins={NUMBER_PLUGINS}
                    spinTiming={NUMBER_SPIN_TIMING}
                    transformTiming={NUMBER_TRANSFORM_TIMING}
                  />
                </span>
                <span className="text-[11.5px] text-muted-foreground">
                  {summaryPct !== null ? `段 · ${summaryPct}%` : "段"}
                </span>
                <span className="hidden text-[11px] text-muted-foreground/80 sm:inline">
                  {`· ${d.breakdownEntriesUnit(summaryEntries)}`}
                </span>
              </div>
            </div>

            {/* Segmented proportion bar */}
            <div role="presentation" className="flex h-[18px] w-full items-stretch gap-[3px]">
              {activeData.items.map((item, idx) => {
                const isNamedClient = effectiveTab === "client" && item.key !== "__other__";
                const isHovered = hoveredKey === item.key;
                const dimmed = hoveredKey !== null && !isHovered;
                const pct = Math.round(item.share * 100);
                const segStyle = { backgroundColor: item.color };
                const segOpacity = isHovered ? 1 : dimmed ? 0.26 : 0.92;
                const trackStyle = { flexGrow: Math.max(item.share, 0.03), flexBasis: 0 };
                const segTransition = shouldAnimate
                  ? {
                      scaleX: { duration: 0.24, delay: idx * 0.025, ease: VIEW_SWAP_ENTER.ease },
                      opacity: { duration: 0.14, ease: VIEW_SWAP_ENTER.ease },
                    }
                  : { duration: 0.14, ease: VIEW_SWAP_ENTER.ease };

                const segNode = isNamedClient ? (
                  <m.button
                    type="button"
                    aria-label={`${d.breakdownOpenClientAria(item.label)}（${d.breakdownSessionsUnit(item.sessions)}，${pct}%）`}
                    initial={shouldAnimate ? { scaleX: 0.2, opacity: 0 } : false}
                    animate={{ scaleX: 1, opacity: segOpacity }}
                    transition={segTransition}
                    style={segStyle}
                    onPointerEnter={(e) => handlePointerHover(e.pointerType, item.key)}
                    onFocus={() => setHoveredKey(item.key)}
                    onBlur={() => setHoveredKey((cur) => (cur === item.key ? null : cur))}
                    onClick={() => void navigate(`${paths.raw}?client=${encodeURIComponent(item.key)}`)}
                    className={cn(
                      SEG_CLASS,
                      "cursor-pointer focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring",
                      isHovered && "[@media(hover:hover)_and_(pointer:fine)]:scale-y-[1.16]",
                    )}
                  />
                ) : (
                  <m.div
                    aria-hidden="true"
                    initial={shouldAnimate ? { scaleX: 0.2, opacity: 0 } : false}
                    animate={{ scaleX: 1, opacity: segOpacity }}
                    transition={segTransition}
                    style={segStyle}
                    onPointerEnter={(e) => handlePointerHover(e.pointerType, item.key)}
                    className={cn(SEG_CLASS, isHovered && "[@media(hover:hover)_and_(pointer:fine)]:scale-y-[1.16]")}
                  />
                );

                return item.key === "__other__" && item.children?.length ? (
                  <TooltipHint
                    key={item.key}
                    variant="card"
                    side="top"
                    content={<OtherChildrenTooltip item={item} tab={effectiveTab} />}
                  >
                    <div className="flex min-w-[6px] items-stretch" style={trackStyle}>
                      {segNode}
                    </div>
                  </TooltipHint>
                ) : (
                  <div key={item.key} className="flex min-w-[6px] items-stretch" style={trackStyle}>
                    {segNode}
                  </div>
                );
              })}
            </div>

            {/* Clean interactive ranking list (no duplicate mini progress bars) */}
            <ul className="flex flex-1 flex-col gap-0.5">
              {activeData.items.map((item) => {
                const isNamedClient = effectiveTab === "client" && item.key !== "__other__";
                const isOther = item.key === "__other__" && Boolean(item.children?.length);
                const pct = Math.round(item.share * 100);
                const isHighlighted = hoveredKey === item.key;
                const dimmed = hoveredKey !== null && !isHighlighted;

                const rowContent = (
                  <div className="flex w-full min-w-0 items-center justify-between gap-2.5">
                    <span className="inline-flex min-w-0 flex-1 items-center gap-2">
                      {isNamedClient ? (
                        <ClientIcon client={item.key} className="size-3.5 shrink-0" />
                      ) : (
                        <span
                          className="size-2 shrink-0 rounded-full"
                          style={{ backgroundColor: item.color }}
                          aria-hidden="true"
                        />
                      )}
                      <span
                        className={cn(
                          "truncate text-[12.5px] font-medium text-foreground",
                          effectiveTab === "machine" && "font-mono text-[12px]",
                        )}
                      >
                        {item.label}
                      </span>
                    </span>

                    <span className="flex shrink-0 items-baseline gap-2.5 font-mono tabular-nums">
                      <span className="hidden text-[11px] text-muted-foreground/80 sm:inline">
                        {d.breakdownEntriesUnit(item.entries)}
                      </span>
                      <span className="min-w-[2.25rem] text-right text-[12px] font-semibold text-foreground">
                        {item.sessions}
                      </span>
                      <span className="min-w-[2.25rem] text-right text-[11.5px] text-muted-foreground">{pct}%</span>
                      {effectiveTab === "client" ? (
                        isNamedClient ? (
                          <ChevronRight
                            className="size-3 self-center text-muted-foreground/55 transition-transform duration-150 ease-[var(--ease-ui)] group-hover/row:translate-x-0.5 group-hover/row:text-foreground motion-reduce:transform-none"
                            aria-hidden="true"
                          />
                        ) : (
                          <span className="inline-block w-3" aria-hidden="true" />
                        )
                      ) : null}
                    </span>
                  </div>
                );

                const rowNode = isNamedClient ? (
                  <button
                    type="button"
                    aria-label={`${d.breakdownOpenClientAria(item.label)}（${d.breakdownSessionsUnit(item.sessions)}，${pct}%）`}
                    onClick={() => void navigate(`${paths.raw}?client=${encodeURIComponent(item.key)}`)}
                    onFocus={() => setHoveredKey(item.key)}
                    onBlur={() => setHoveredKey((cur) => (cur === item.key ? null : cur))}
                    className={cn(
                      "group/row pressable w-full rounded-lg px-2 py-1.5 text-left transition-[background-color,opacity] duration-150 hover:bg-muted/65 focus-visible:outline-2 focus-visible:outline-ring",
                      isHighlighted && "bg-muted/65",
                      dimmed && "opacity-45",
                    )}
                  >
                    {rowContent}
                  </button>
                ) : (
                  <div
                    tabIndex={isOther ? 0 : undefined}
                    onFocus={isOther ? () => setHoveredKey(item.key) : undefined}
                    onBlur={isOther ? () => setHoveredKey((cur) => (cur === item.key ? null : cur)) : undefined}
                    className={cn(
                      "w-full rounded-lg px-2 py-1.5 transition-[background-color,opacity] duration-150",
                      isOther && "focus-visible:outline-2 focus-visible:outline-ring",
                      isHighlighted && "bg-muted/55",
                      dimmed && "opacity-45",
                    )}
                  >
                    {rowContent}
                  </div>
                );

                return (
                  <li key={item.key} onPointerEnter={(e) => handlePointerHover(e.pointerType, item.key)}>
                    {isOther ? (
                      <TooltipHint
                        variant="card"
                        side="left"
                        content={<OtherChildrenTooltip item={item} tab={effectiveTab} />}
                      >
                        {rowNode}
                      </TooltipHint>
                    ) : (
                      rowNode
                    )}
                  </li>
                );
              })}
            </ul>

            {effectiveTab === "project" && activeData.untaggedSessions > 0 && (
              <p className="text-right text-[11px] text-muted-foreground/80">
                {d.breakdownUntagged(activeData.untaggedSessions)}
              </p>
            )}
          </m.div>
        </AnimatePresence>
      )}
    </section>
  );
}
