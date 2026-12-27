import { continuous } from "@number-flow/react";

export const NUMBER_PLUGINS = [continuous];
export const NUMBER_SPIN_TIMING: EffectTiming = { duration: 600, easing: "cubic-bezier(0.23, 1, 0.32, 1)" };
export const NUMBER_TRANSFORM_TIMING: EffectTiming = { duration: 480, easing: "cubic-bezier(0.23, 1, 0.32, 1)" };

export const CHART_COLORS = [
  "var(--chart-1)",
  "var(--chart-2)",
  "var(--chart-3)",
  "var(--chart-4)",
  "var(--chart-5)",
] as const;

export function formatCompact(value: number): string {
  if (value >= 10_000) return `${(value / 1000).toFixed(1).replace(/\.0$/, "")}k`;
  if (value >= 1_000) return `${(value / 1000).toFixed(1).replace(/\.0$/, "")}k`;
  return String(value);
}

export function formatAxisDate(key: string): string {
  return `${key.slice(5, 7)}/${key.slice(8, 10)}`;
}
