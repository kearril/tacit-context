import NumberFlow, { continuous, NumberFlowGroup } from "@number-flow/react";
import * as m from "motion/react-m";
import { useId, useMemo, useState } from "react";
import { Link, useNavigate } from "react-router";
import {
  Area,
  AreaChart,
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
import { dateKey, normalizeDayKey, shiftDateKey } from "@/lib/format";
import { NAV_PILL_SPRING } from "@/lib/motion";
import { paths } from "@/lib/routes";
import { usePrefersReducedMotion } from "@/lib/theme";
import { cn } from "@/lib/utils";

type RawItem = components["schemas"]["RawItem"];
type PageItem = components["schemas"]["PageItem"];
type ContextStatus = components["schemas"]["ContextStatus"];

const d = copy.overview.dashboard;
const mCopy = copy.overview.metrics;
const NUMBER_PLUGINS = [continuous];
const NUMBER_SPIN_TIMING: EffectTiming = { duration: 600, easing: "cubic-bezier(0.23, 1, 0.32, 1)" };
const NUMBER_TRANSFORM_TIMING: EffectTiming = { duration: 480, easing: "cubic-bezier(0.23, 1, 0.32, 1)" };

const CHART_COLORS = [
  "var(--chart-1)",
  "var(--chart-2)",
  "var(--chart-3)",
  "var(--chart-4)",
  "var(--chart-5)",
] as const;

function formatCompact(value: number): string {
  if (value >= 10_000) return `${(value / 1000).toFixed(1).replace(/\.0$/, "")}k`;
  if (value >= 1_000) return `${(value / 1000).toFixed(1).replace(/\.0$/, "")}k`;
  return String(value);
}

function formatAxisDate(key: string): string {
  return `${key.slice(5, 7)}/${key.slice(8, 10)}`;
}

/* -------------------------------------------------------------------------- */
/*  Vector Coverage Ring (anchor visual inside Device/Runtime panel)          */
/* -------------------------------------------------------------------------- */

export function VectorCoverageRing({
  configured,
  percent,
  embedded,
  total,
}: {
  readonly configured: boolean;
  readonly percent: number | null;
  readonly embedded: number;
  readonly total: number;
}) {
  const radius = 26;
  const circumference = 2 * Math.PI * radius;
  const clamped = Math.min(100, Math.max(0, percent ?? 0));
  const offset = circumference * (1 - clamped / 100);

  return (
    <div className="flex flex-row items-center gap-3 sm:w-[116px] sm:flex-col sm:gap-1.5 sm:text-center">
      <div className="relative flex size-[66px] shrink-0 items-center justify-center">
        <svg viewBox="0 0 64 64" className="size-[66px] -rotate-90" aria-hidden="true">
          <circle
            cx="32"
            cy="32"
            r={radius}
            fill="none"
            stroke="var(--border)"
            strokeWidth="4.2"
            strokeDasharray={configured ? undefined : "3.2 4"}
            opacity={configured ? 0.65 : 0.9}
          />
          {configured && (
            <circle
              cx="32"
              cy="32"
              r={radius}
              fill="none"
              stroke="var(--chart-1)"
              strokeWidth="4.2"
              strokeLinecap="round"
              strokeDasharray={circumference}
              strokeDashoffset={offset}
              className="transition-[stroke-dashoffset] duration-500 ease-[var(--ease-ui)]"
            />
          )}
        </svg>
        <span className="absolute font-mono text-[13px] font-semibold tracking-[-0.02em] text-foreground tabular-nums">
          {configured ? `${clamped}%` : "—"}
        </span>
      </div>
      <div className="min-w-0">
        <span className="block text-[11px] font-medium text-muted-foreground">{d.vectorsLabel}</span>
        {configured ? (
          <span className="mt-0.5 block truncate font-mono text-[11px] font-medium text-foreground/85 tabular-nums">
            {d.vectorsChunks(embedded, total)}
          </span>
        ) : (
          <Link
            to={paths.settings}
            className="mt-0.5 inline-block text-[11.5px] font-medium text-muted-foreground no-underline transition-colors hover:text-primary"
          >
            {d.vectorsUnconfigured}
          </Link>
        )}
      </div>
    </div>
  );
}

/* -------------------------------------------------------------------------- */
/*  Memory Growth Cumulative Area Chart (Row 2 Left)                          */
/* -------------------------------------------------------------------------- */

type TrendMetric = "sessions" | "pages";

interface GrowthPoint {
  readonly date: string;
  readonly label: string;
  readonly sessions: number;
  readonly pages: number;
  readonly addedSessions: number;
  readonly addedPages: number;
}

interface GrowthTooltipProps {
  readonly active?: boolean;
  readonly payload?: readonly { readonly payload?: GrowthPoint }[];
}

function GrowthTooltip({ active, payload }: GrowthTooltipProps) {
  const point = payload?.[0]?.payload;
  if (!active || !point) return null;
  return (
    <div className="jade-glass-strong min-w-[168px] rounded-xl px-3 py-2 text-xs">
      <div className="mb-1.5 font-mono text-[11px] font-semibold text-foreground">{point.date}</div>
      <div className="flex flex-col gap-1">
        <div className="flex items-center justify-between gap-4">
          <span className="inline-flex items-center gap-1.5 text-muted-foreground">
            <span className="size-2 rounded-full" style={{ backgroundColor: "var(--chart-1)" }} />
            <span>{d.trendTooltipSessions}</span>
          </span>
          <span className="inline-flex items-baseline gap-1 font-mono tabular-nums">
            <span className="font-medium text-foreground">{d.trendUnitSessions(point.sessions)}</span>
            {point.addedSessions > 0 && (
              <span className="text-[10.5px] font-semibold text-primary">{d.trendDayDelta(point.addedSessions)}</span>
            )}
          </span>
        </div>
        <div className="flex items-center justify-between gap-4">
          <span className="inline-flex items-center gap-1.5 text-muted-foreground">
            <span className="size-2 rounded-full" style={{ backgroundColor: "var(--chart-2)" }} />
            <span>{d.trendTooltipPages}</span>
          </span>
          <span className="inline-flex items-baseline gap-1 font-mono tabular-nums">
            <span className="font-medium text-foreground">{d.trendUnitPages(point.pages)}</span>
            {point.addedPages > 0 && (
              <span className="text-[10.5px] font-semibold text-primary">{d.trendDayDelta(point.addedPages)}</span>
            )}
          </span>
        </div>
      </div>
    </div>
  );
}

function dayDiffInclusive(startKey: string, endKey: string): number {
  const start = new Date(`${startKey}T00:00:00Z`).getTime();
  const end = new Date(`${endKey}T00:00:00Z`).getTime();
  if (Number.isNaN(start) || Number.isNaN(end) || end < start) return 1;
  return Math.round((end - start) / 86_400_000) + 1;
}

export function ActivityTrendChart({
  sessions,
  pages,
  context,
  showValues,
}: {
  readonly sessions: readonly RawItem[];
  readonly pages: readonly PageItem[];
  readonly context: ContextStatus | undefined;
  readonly showValues: boolean;
}) {
  const [metric, setMetric] = useState<TrendMetric>("sessions");
  const prefersReducedMotion = usePrefersReducedMotion();
  const gradientId = useId();

  const { series, recent30Added, hasAnyData } = useMemo(() => {
    const today = dateKey(new Date());
    const recent30Start = shiftDateKey(today, -29);
    // SIMPLIFIED: Cap cumulative trend span at 365 days so outlier early dates do not produce thousands of chart points; older entries roll into the initial baseline.
    const maxStart = shiftDateKey(today, -364);

    let earliest: string | null = null;
    for (const s of sessions) {
      const k = normalizeDayKey(s.ended ?? s.started);
      if (k && k <= today && (!earliest || k < earliest)) earliest = k;
    }
    for (const p of pages) {
      const k = normalizeDayKey(p.updated);
      if (k && k <= today && (!earliest || k < earliest)) earliest = k;
    }

    const minStart = shiftDateKey(today, -13);
    const rawStart = earliest && earliest < minStart ? earliest : minStart;
    const startKey = rawStart < maxStart ? maxStart : rawStart;
    const totalDays = dayDiffInclusive(startKey, today);

    let baselineSessions = 0;
    let baselinePages = 0;
    let recent30Sessions = 0;
    let recent30Pages = 0;
    const dailyMap = new Map<string, { sessions: number; pages: number }>();

    for (const s of sessions) {
      const rawKey = normalizeDayKey(s.ended ?? s.started);
      if (!rawKey || rawKey < startKey) {
        baselineSessions += 1;
        continue;
      }
      const k = rawKey > today ? today : rawKey;
      if (k >= recent30Start) recent30Sessions += 1;
      const bucket = dailyMap.get(k) ?? { sessions: 0, pages: 0 };
      bucket.sessions += 1;
      dailyMap.set(k, bucket);
    }

    for (const p of pages) {
      const rawKey = normalizeDayKey(p.updated);
      if (!rawKey || rawKey < startKey) {
        baselinePages += 1;
        continue;
      }
      const k = rawKey > today ? today : rawKey;
      if (k >= recent30Start) recent30Pages += 1;
      const bucket = dailyMap.get(k) ?? { sessions: 0, pages: 0 };
      bucket.pages += 1;
      dailyMap.set(k, bucket);
    }

    const points: GrowthPoint[] = [];
    let runningSessions = baselineSessions;
    let runningPages = baselinePages;

    for (let i = 0; i < totalDays; i++) {
      const k = shiftDateKey(startKey, i);
      const b = dailyMap.get(k);
      const dayS = b?.sessions ?? 0;
      const dayP = b?.pages ?? 0;
      runningSessions += dayS;
      runningPages += dayP;
      points.push({
        date: k,
        label: formatAxisDate(k),
        sessions: runningSessions,
        pages: runningPages,
        addedSessions: dayS,
        addedPages: dayP,
      });
    }

    return {
      series: points,
      recent30Added: { sessions: recent30Sessions, pages: recent30Pages },
      hasAnyData: runningSessions > 0 || runningPages > 0,
    };
  }, [sessions, pages]);

  const strokeColor = metric === "sessions" ? "var(--chart-1)" : "var(--chart-2)";
  const totalSessions = context?.totalTranscripts ?? sessions.length;
  const totalPages = context?.pages ?? pages.length;
  const activeWs = context?.activeWorkstreams ?? 0;
  const totalWs = context?.totalWorkstreams ?? 0;

  return (
    <section
      aria-label={d.trendLabel}
      className="panel-surface flex h-full min-w-0 flex-col justify-between gap-3 rounded-2xl p-4"
    >
      {/* Header + metric toggle */}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-[14px] font-semibold tracking-[-0.015em] text-foreground">{d.trendTitle}</h2>

        <div
          role="tablist"
          aria-label={d.trendTitle}
          className="inline-flex items-center rounded-lg border border-border/75 bg-surface p-0.5"
        >
          {(
            [
              { id: "sessions", label: d.trendMetricSessions },
              { id: "pages", label: d.trendMetricPages },
            ] as const
          ).map((item) => {
            const active = metric === item.id;
            return (
              <button
                key={item.id}
                type="button"
                role="tab"
                aria-selected={active}
                onClick={() => setMetric(item.id)}
                className={cn(
                  "relative rounded-md px-2 py-0.5 text-[11.5px] font-medium transition-colors",
                  active ? "text-foreground" : "text-muted-foreground hover:text-foreground",
                )}
              >
                {active && (
                  <m.span
                    layoutId="trend-metric-pill"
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

      {/* Inline KPI strip: Raw Sessions, Pages, Active Workstreams */}
      <NumberFlowGroup>
        <div
          aria-label={copy.overview.metricsLabel}
          className="grid grid-cols-3 divide-x divide-border/65 border-y border-border/55 py-2"
        >
          <Link to={paths.raw} className="group flex flex-col gap-0.5 pr-3 no-underline">
            <span className="text-[11px] font-medium text-muted-foreground">{mCopy.transcripts}</span>
            <div className="flex flex-wrap items-baseline gap-x-1.5">
              <span className="text-[19px] leading-tight font-semibold tracking-[-0.025em] text-foreground tabular-nums transition-colors group-hover:text-primary">
                <NumberFlow
                  value={showValues ? totalSessions : 0}
                  plugins={NUMBER_PLUGINS}
                  spinTiming={NUMBER_SPIN_TIMING}
                  transformTiming={NUMBER_TRANSFORM_TIMING}
                />
              </span>
              <span className="font-mono text-[10.5px] text-muted-foreground tabular-nums">
                {d.trendRecent30Added(recent30Added.sessions)}
              </span>
            </div>
          </Link>

          <Link to={paths.pages} className="group flex flex-col gap-0.5 px-3 no-underline">
            <span className="text-[11px] font-medium text-muted-foreground">{mCopy.pages}</span>
            <div className="flex flex-wrap items-baseline gap-x-1.5">
              <span className="text-[19px] leading-tight font-semibold tracking-[-0.025em] text-foreground tabular-nums transition-colors group-hover:text-primary">
                <NumberFlow
                  value={showValues ? totalPages : 0}
                  plugins={NUMBER_PLUGINS}
                  spinTiming={NUMBER_SPIN_TIMING}
                  transformTiming={NUMBER_TRANSFORM_TIMING}
                />
              </span>
              <span className="font-mono text-[10.5px] text-muted-foreground tabular-nums">
                {d.trendRecent30Added(recent30Added.pages)}
              </span>
            </div>
          </Link>

          <Link to={paths.workstreams} className="group flex flex-col gap-0.5 pl-3 no-underline">
            <span className="text-[11px] font-medium text-muted-foreground">{mCopy.workstreams}</span>
            <div className="flex flex-wrap items-baseline gap-x-1.5">
              <span className="text-[19px] leading-tight font-semibold tracking-[-0.025em] text-foreground tabular-nums transition-colors group-hover:text-primary">
                <NumberFlow
                  value={showValues ? activeWs : 0}
                  plugins={NUMBER_PLUGINS}
                  spinTiming={NUMBER_SPIN_TIMING}
                  transformTiming={NUMBER_TRANSFORM_TIMING}
                />
              </span>
              {totalWs > 0 && (
                <span className="font-mono text-[10.5px] text-muted-foreground tabular-nums">
                  {mCopy.workstreamsTotal(totalWs)}
                </span>
              )}
            </div>
          </Link>
        </div>
      </NumberFlowGroup>

      {/* Recharts Cumulative Area Chart */}
      <div className="h-[192px] w-full min-w-0">
        {!hasAnyData ? (
          <div className="flex h-full items-center justify-center text-xs text-muted-foreground">{d.trendEmpty}</div>
        ) : (
          <ResponsiveContainer width="100%" height="100%" minWidth={0} initialDimension={{ width: 520, height: 192 }}>
            <AreaChart data={series} margin={{ top: 6, right: 6, left: -12, bottom: 0 }}>
              <defs>
                <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
                  <stop offset="5%" stopColor={strokeColor} stopOpacity={0.28} />
                  <stop offset="95%" stopColor={strokeColor} stopOpacity={0.01} />
                </linearGradient>
              </defs>
              <CartesianGrid vertical={false} stroke="var(--border)" strokeDasharray="3 3" strokeOpacity={0.65} />
              <XAxis
                dataKey="label"
                tickLine={false}
                axisLine={false}
                tickMargin={8}
                minTickGap={38}
                tick={{ fontSize: 11, fill: "var(--muted-foreground)" }}
              />
              <YAxis
                tickLine={false}
                axisLine={false}
                tickMargin={4}
                width={44}
                allowDecimals={false}
                tickFormatter={formatCompact}
                tick={{ fontSize: 11, fill: "var(--muted-foreground)" }}
              />
              <Tooltip
                cursor={{ stroke: "var(--border)", strokeWidth: 1, strokeDasharray: "3 3" }}
                content={<GrowthTooltip />}
              />
              <Area
                type="monotone"
                dataKey={metric}
                stroke={strokeColor}
                strokeWidth={2}
                fill={`url(#${gradientId})`}
                activeDot={{ r: 4, strokeWidth: 2, stroke: "var(--card)", fill: strokeColor }}
                isAnimationActive={!prefersReducedMotion}
                animationDuration={460}
              />
            </AreaChart>
          </ResponsiveContainer>
        )}
      </div>
    </section>
  );
}

/* -------------------------------------------------------------------------- */
/*  Session Breakdown Chart (Row 2 Right: Project Bar + Client/Machine Donut) */
/* -------------------------------------------------------------------------- */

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
}: {
  readonly sessions: readonly RawItem[];
  readonly showValues: boolean;
}) {
  const navigate = useNavigate();
  const [tab, setTab] = useState<BreakdownTab>("project");
  const [hoveredKey, setHoveredKey] = useState<string | null>(null);
  const prefersReducedMotion = usePrefersReducedMotion();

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
                  isAnimationActive={!prefersReducedMotion}
                  animationDuration={420}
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
                isAnimationActive={!prefersReducedMotion}
                animationDuration={420}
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
