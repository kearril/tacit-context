import NumberFlow, { NumberFlowGroup } from "@number-flow/react";
import * as m from "motion/react-m";
import { useId, useMemo, useState } from "react";
import { Link } from "react-router";
import { Area, AreaChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import type { components } from "@/api/schema";
import { copy } from "@/copy";
import { dateKey, normalizeDayKey, shiftDateKey } from "@/lib/format";
import { NAV_PILL_SPRING } from "@/lib/motion";
import { paths } from "@/lib/routes";
import { usePrefersReducedMotion } from "@/lib/theme";
import { cn } from "@/lib/utils";
import { NUMBER_PLUGINS, NUMBER_SPIN_TIMING, NUMBER_TRANSFORM_TIMING } from "./chart-theme";

type RawItem = components["schemas"]["RawItem"];
type PageItem = components["schemas"]["PageItem"];
type ContextStatus = components["schemas"]["ContextStatus"];

const d = copy.overview.dashboard;
const mCopy = copy.overview.metrics;

function formatCompact(value: number): string {
  if (value >= 10_000) return `${(value / 1000).toFixed(1).replace(/\.0$/, "")}k`;
  if (value >= 1_000) return `${(value / 1000).toFixed(1).replace(/\.0$/, "")}k`;
  return String(value);
}

function formatAxisDate(key: string): string {
  return `${key.slice(5, 7)}/${key.slice(8, 10)}`;
}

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
  animateOnMount = true,
}: {
  readonly sessions: readonly RawItem[];
  readonly pages: readonly PageItem[];
  readonly context: ContextStatus | undefined;
  readonly showValues: boolean;
  readonly animateOnMount?: boolean;
}) {
  const [metric, setMetric] = useState<TrendMetric>("sessions");
  const [interacted, setInteracted] = useState(false);
  const prefersReducedMotion = usePrefersReducedMotion();
  const gradientId = useId();
  const chartAnimated = !prefersReducedMotion && (animateOnMount || interacted);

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
                onClick={() => {
                  setInteracted(true);
                  setMetric(item.id);
                }}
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
                isAnimationActive={chartAnimated}
                animationDuration={320}
              />
            </AreaChart>
          </ResponsiveContainer>
        )}
      </div>
    </section>
  );
}
