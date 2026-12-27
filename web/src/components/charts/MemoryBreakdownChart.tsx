import NumberFlow from "@number-flow/react";
import * as m from "motion/react-m";
import { useMemo, useState } from "react";
import { useNavigate } from "react-router";
import {
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  LabelList,
  Pie,
  PieChart,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from "recharts";
import type { components } from "@/api/schema";
import { ClientIcon } from "@/components/ClientIcon";
import { clientDisplayName, copy } from "@/copy";
import { NAV_PILL_SPRING } from "@/lib/motion";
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
  readonly share: number;
  readonly color: string;
  readonly children?: readonly BreakdownSubItem[];
}

interface BreakdownTooltipProps {
  readonly active?: boolean;
  readonly payload?: readonly { readonly payload?: BreakdownItem }[];
  readonly tab: BreakdownTab;
}

function BreakdownTooltip({ active, payload, tab }: BreakdownTooltipProps) {
  const item = payload?.[0]?.payload;
  if (!active || !item) return null;
  const isClient = tab === "client" && item.key !== "__other__";
  const hiddenChildrenCount = item.children && item.children.length > 5 ? item.children.length - 5 : 0;

  return (
    <div className="jade-glass-strong min-w-[152px] rounded-xl px-3 py-2 text-xs">
      <div className="mb-1 flex items-center gap-1.5 font-medium text-foreground">
        {isClient ? (
          <ClientIcon client={item.key} className="size-3.5 shrink-0" />
        ) : (
          <span className="size-2 shrink-0 rounded-full" style={{ backgroundColor: item.color }} />
        )}
        <span className="truncate">{item.label}</span>
      </div>
      <div className="flex items-center justify-between gap-4 text-muted-foreground">
        <span>{d.breakdownSessionsUnit(item.sessions)}</span>
        <span className="font-mono font-medium text-foreground tabular-nums">{Math.round(item.share * 100)}%</span>
      </div>
      {item.children && item.children.length > 0 && (
        <div className="mt-1.5 flex flex-col gap-1 border-t border-border/55 pt-1.5 text-[11px]">
          {item.children.slice(0, 5).map((child) => (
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
          {hiddenChildrenCount > 0 && (
            <span className="text-[10.5px] text-muted-foreground/80">{d.breakdownMoreHidden(hiddenChildrenCount)}</span>
          )}
        </div>
      )}
    </div>
  );
}

function buildBreakdown(
  sessions: readonly RawItem[],
  getKey: (s: RawItem) => string | null,
  getLabel: (key: string) => string,
  maxItems: number,
  groupRest: boolean,
): BreakdownItem[] {
  const buckets = new Map<string, number>();
  let total = 0;
  for (const s of sessions) {
    const k = getKey(s);
    if (!k) continue;
    total += 1;
    buckets.set(k, (buckets.get(k) ?? 0) + 1);
  }
  if (total === 0) return [];

  const sorted = [...buckets.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));

  // Only fold tail into "Other" when there are strictly more than maxItems entries
  const shouldFold = groupRest && sorted.length > maxItems;
  const visibleCount = shouldFold ? Math.max(1, maxItems - 1) : maxItems;
  const top = sorted.slice(0, visibleCount);
  const rest = shouldFold ? sorted.slice(visibleCount) : [];

  const items: BreakdownItem[] = top.map(([key, count], idx) => ({
    key,
    label: getLabel(key),
    sessions: count,
    share: count / total,
    color: CHART_COLORS[idx % CHART_COLORS.length],
  }));

  if (rest.length > 0) {
    const restSessions = rest.reduce((acc, [, count]) => acc + count, 0);
    items.push({
      key: "__other__",
      label: d.breakdownOther(rest.length),
      sessions: restSessions,
      share: restSessions / total,
      color: CHART_COLORS[4],
      children: rest.map(([key, count]) => ({
        key,
        label: getLabel(key),
        sessions: count,
      })),
    });
  }

  return items;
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
  const chartAnimated = !prefersReducedMotion && (animateOnMount || interacted);

  const clientData = useMemo(
    () =>
      buildBreakdown(
        sessions,
        (s) => s.client || null,
        (k) => clientDisplayName(k),
        5,
        true,
      ),
    [sessions],
  );

  const machineData = useMemo(
    () =>
      buildBreakdown(
        sessions,
        (s) => s.machine || null,
        (k) => k,
        5,
        true,
      ),
    [sessions],
  );

  const projectData = useMemo(
    () =>
      buildBreakdown(
        sessions,
        (s) => s.project?.trim() || null,
        (k) => k,
        6,
        false,
      ),
    [sessions],
  );

  const hasMultipleMachines = machineData.length > 1;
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

  const donutItems = effectiveTab === "client" ? clientData : machineData;
  const totalSessions = sessions.length;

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
      {totalSessions === 0 ? (
        <div className="flex min-h-[220px] flex-1 items-center justify-center text-xs text-muted-foreground">
          {d.breakdownEmpty}
        </div>
      ) : effectiveTab === "project" ? (
        projectData.length === 0 ? (
          <div className="flex min-h-[220px] flex-1 items-center justify-center text-xs text-muted-foreground">
            {d.breakdownProjectEmpty}
          </div>
        ) : (
          <div className="h-[238px] w-full min-w-0">
            <ResponsiveContainer width="100%" height="100%" minWidth={0} initialDimension={{ width: 420, height: 238 }}>
              <BarChart data={projectData} layout="vertical" margin={{ top: 4, right: 38, left: 4, bottom: 4 }}>
                <CartesianGrid horizontal={false} stroke="var(--border)" strokeDasharray="3 3" strokeOpacity={0.5} />
                <XAxis type="number" hide />
                <YAxis
                  type="category"
                  dataKey="label"
                  width={106}
                  tickLine={false}
                  axisLine={false}
                  tick={{ fontSize: 11.5, fill: "var(--foreground)" }}
                  tickFormatter={(v: string) => (v.length > 14 ? `${v.slice(0, 13)}…` : v)}
                />
                <Tooltip
                  cursor={{ fill: "var(--muted)", opacity: 0.45 }}
                  content={<BreakdownTooltip tab="project" />}
                />
                <Bar
                  dataKey="sessions"
                  barSize={16}
                  radius={[0, 6, 6, 0]}
                  isAnimationActive={chartAnimated}
                  animationDuration={280}
                >
                  {projectData.map((entry, idx) => (
                    <Cell key={entry.key} fill={idx === 0 ? "var(--chart-1)" : "var(--chart-2)"} fillOpacity={0.86} />
                  ))}
                  <LabelList
                    dataKey="sessions"
                    position="right"
                    offset={8}
                    style={{ fontSize: 11, fill: "var(--muted-foreground)", fontFamily: "var(--font-mono)" }}
                  />
                </Bar>
              </BarChart>
            </ResponsiveContainer>
          </div>
        )
      ) : (
        <div className="flex min-h-[238px] flex-1 flex-col items-center justify-center gap-4 sm:flex-row sm:justify-between">
          {/* Fixed-proportion Donut Chart */}
          <div className="relative flex size-[176px] shrink-0 items-center justify-center">
            <PieChart width={176} height={176}>
              <Pie
                data={donutItems}
                dataKey="sessions"
                nameKey="label"
                cx="50%"
                cy="50%"
                innerRadius={52}
                outerRadius={76}
                paddingAngle={donutItems.length > 1 ? 3 : 0}
                cornerRadius={5}
                stroke="none"
                isAnimationActive={chartAnimated}
                animationDuration={280}
                onMouseEnter={(_, idx) => setHoveredKey(donutItems[idx]?.key ?? null)}
                onMouseLeave={() => setHoveredKey(null)}
              >
                {donutItems.map((entry) => {
                  const dimmed = hoveredKey !== null && hoveredKey !== entry.key;
                  return (
                    <Cell
                      key={entry.key}
                      fill={entry.color}
                      fillOpacity={dimmed ? 0.35 : 0.92}
                      className={cn(
                        "transition-opacity duration-150",
                        effectiveTab === "client" && entry.key !== "__other__" && "cursor-pointer",
                      )}
                      onClick={() => {
                        if (effectiveTab === "client" && entry.key !== "__other__") {
                          void navigate(`${paths.raw}?client=${encodeURIComponent(entry.key)}`);
                        }
                      }}
                    />
                  );
                })}
              </Pie>
              <Tooltip content={<BreakdownTooltip tab={effectiveTab} />} />
            </PieChart>

            <div className="pointer-events-none absolute inset-0 flex flex-col items-center justify-center text-center">
              <span className="text-[22px] leading-none font-semibold tracking-[-0.03em] text-foreground tabular-nums">
                <NumberFlow
                  value={showValues ? totalSessions : 0}
                  plugins={NUMBER_PLUGINS}
                  spinTiming={NUMBER_SPIN_TIMING}
                  transformTiming={NUMBER_TRANSFORM_TIMING}
                />
              </span>
              <span className="mt-1 text-[10.5px] text-muted-foreground">{d.breakdownCenterSessions}</span>
            </div>
          </div>

          {/* Interactive Legend List */}
          <ul className="flex w-full min-w-0 flex-1 flex-col gap-2">
            {donutItems.map((item) => {
              const isNamedClient = effectiveTab === "client" && item.key !== "__other__";
              const pct = Math.round(item.share * 100);
              const isHighlighted = hoveredKey === item.key;

              const inner = (
                <div className="flex w-full min-w-0 flex-col gap-1">
                  <div className="flex items-center justify-between gap-2">
                    <span className="inline-flex min-w-0 items-center gap-2">
                      {isNamedClient ? (
                        <ClientIcon client={item.key} className="size-3.5 shrink-0" />
                      ) : (
                        <span className="size-2 shrink-0 rounded-full" style={{ backgroundColor: item.color }} />
                      )}
                      <span
                        className={cn(
                          "truncate text-xs font-medium text-foreground",
                          effectiveTab === "machine" && "font-mono text-[11.5px]",
                        )}
                      >
                        {item.label}
                      </span>
                    </span>
                    <span className="shrink-0 font-mono text-[11.5px] text-muted-foreground tabular-nums">
                      <strong className="font-semibold text-foreground">{item.sessions}</strong>
                      <span className="ml-1 text-[10.5px]">{pct}%</span>
                    </span>
                  </div>
                  <div className="h-1 w-full overflow-hidden rounded-full bg-muted/80">
                    <div
                      className="h-full rounded-full transition-[width] duration-400 ease-[var(--ease-ui)]"
                      style={{ width: `${Math.max(4, pct)}%`, backgroundColor: item.color, opacity: 0.85 }}
                    />
                  </div>
                </div>
              );

              return (
                <li
                  key={item.key}
                  onMouseEnter={() => setHoveredKey(item.key)}
                  onMouseLeave={() => setHoveredKey(null)}
                >
                  {isNamedClient ? (
                    <button
                      type="button"
                      onClick={() => void navigate(`${paths.raw}?client=${encodeURIComponent(item.key)}`)}
                      className={cn(
                        "w-full rounded-lg px-2 py-1.5 text-left transition-colors hover:bg-muted/55",
                        isHighlighted && "bg-muted/55",
                      )}
                    >
                      {inner}
                    </button>
                  ) : (
                    <div className={cn("rounded-lg px-2 py-1.5 transition-colors", isHighlighted && "bg-muted/45")}>
                      {inner}
                    </div>
                  )}
                </li>
              );
            })}
          </ul>
        </div>
      )}
    </section>
  );
}
