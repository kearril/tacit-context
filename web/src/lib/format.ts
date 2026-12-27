import type { components } from "@/api/schema";
import { copy } from "@/copy";

export type TacitStatus = components["schemas"]["TacitStatus"];

export function dateKey(date: Date): string {
  const y = date.getFullYear();
  const m = String(date.getMonth() + 1).padStart(2, "0");
  const d = String(date.getDate()).padStart(2, "0");
  return `${y}-${m}-${d}`;
}

export function shiftDateKey(key: string, days: number): string {
  const [y, m, d] = key.split("-").map(Number);
  const dt = new Date(y, (m ?? 1) - 1, d ?? 1);
  dt.setDate(dt.getDate() + days);
  return dateKey(dt);
}

export function normalizeDayKey(isoOrDate: string | null | undefined): string | null {
  if (!isoOrDate) return null;
  const trimmed = isoOrDate.trim();
  if (/^\d{4}-\d{2}-\d{2}$/.test(trimmed)) return trimmed;
  const parsed = new Date(trimmed);
  if (Number.isNaN(parsed.getTime())) return null;
  return dateKey(parsed);
}

const CLOCK_FMT = new Intl.DateTimeFormat("zh-CN", { hour: "2-digit", minute: "2-digit", hour12: false });
const SHORT_DATE_FMT = new Intl.DateTimeFormat("zh-CN", { month: "2-digit", day: "2-digit" });
const FULL_DATE_FMT = new Intl.DateTimeFormat("zh-CN", { year: "numeric", month: "2-digit", day: "2-digit" });
const DAY_HEADING_SAME_YEAR_FMT = new Intl.DateTimeFormat("zh-CN", {
  month: "long",
  day: "numeric",
  weekday: "short",
});
const DAY_HEADING_WITH_YEAR_FMT = new Intl.DateTimeFormat("zh-CN", {
  year: "numeric",
  month: "long",
  day: "numeric",
  weekday: "short",
});

export function formatClock(iso: string | null | undefined): string {
  if (!iso) {
    return "";
  }
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return "";
  }
  return CLOCK_FMT.format(date);
}

export function formatShortDate(iso: string | null | undefined): string {
  if (!iso) {
    return "";
  }
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return iso;
  }
  return SHORT_DATE_FMT.format(date);
}

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) {
    return "";
  }
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return iso;
  }
  return `${FULL_DATE_FMT.format(date)} ${CLOCK_FMT.format(date)}`;
}

export function formatDayHeading(key: string, today: string): string {
  if (key === today) {
    return copy.date.today;
  }
  if (key === shiftDateKey(today, -1)) {
    return copy.date.yesterday;
  }
  const [y, m, d] = key.split("-").map(Number);
  const [todayYear] = today.split("-").map(Number);
  const date = new Date(y, (m ?? 1) - 1, d ?? 1);
  return (date.getFullYear() === todayYear ? DAY_HEADING_SAME_YEAR_FMT : DAY_HEADING_WITH_YEAR_FMT).format(date);
}

export function isNewerVersion(candidate: string | null | undefined, current: string | null | undefined): boolean {
  if (!candidate || !current) {
    return false;
  }
  const parse = (v: string) =>
    v
      .replace(/^v/i, "")
      .split("-")[0]
      .split(".")
      .map((part) => Number.parseInt(part, 10) || 0);
  const a = parse(candidate);
  const b = parse(current);
  const len = Math.max(a.length, b.length);
  for (let i = 0; i < len; i++) {
    const diff = (a[i] ?? 0) - (b[i] ?? 0);
    if (diff !== 0) {
      return diff > 0;
    }
  }
  return false;
}

export async function copyText(text: string): Promise<void> {
  if (navigator.clipboard?.writeText) {
    await navigator.clipboard.writeText(text);
    return;
  }
  const area = document.createElement("textarea");
  area.value = text;
  area.setAttribute("readonly", "");
  area.style.position = "fixed";
  area.style.opacity = "0";
  document.body.appendChild(area);
  area.select();
  const ok = document.execCommand("copy");
  document.body.removeChild(area);
  if (!ok) {
    throw new Error("Copy failed");
  }
}
