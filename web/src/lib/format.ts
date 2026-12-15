import type { components } from "@/api/schema";
import { copy } from "@/copy";

export type TacitStatus = components["schemas"]["TacitStatus"];
export type WorkstreamItem = components["schemas"]["WorkstreamItem"];
export type PageItem = components["schemas"]["PageItem"];
export type RawItem = components["schemas"]["RawItem"];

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

export interface PersonaSections {
  readonly global: string;
  readonly domains: readonly {
    readonly name: string;
    readonly trigger: string | null;
    readonly markdown: string;
  }[];
}

/** Splits persona.md into the global top-level section and individual `## Domain: <name>` sections. */
export function splitPersona(markdown: string): PersonaSections {
  const lines = markdown.replace(/\r\n/g, "\n").split("\n");
  const globalLines: string[] = [];
  const domains: { name: string; trigger: string | null; lines: string[] }[] = [];
  let current: { name: string; trigger: string | null; lines: string[] } | null = null;
  let inFence = false;

  for (const line of lines) {
    if (line.trimStart().startsWith("```")) {
      inFence = !inFence;
    }
    if (!inFence) {
      const match = /^##\s+Domain:\s*(.+?)\s*$/i.exec(line);
      if (match) {
        current = { name: match[1] ?? "", trigger: null, lines: [line] };
        domains.push(current);
        continue;
      }
      if (current && /^##\s+/.test(line)) {
        current = null;
      }
    }
    if (current) {
      if (current.trigger === null && /^Trigger:\s*/i.test(line.trim())) {
        current.trigger = line
          .trim()
          .replace(/^Trigger:\s*/i, "")
          .trim();
      }
      current.lines.push(line);
    } else {
      globalLines.push(line);
    }
  }

  return {
    global: globalLines.join("\n").trim(),
    domains: domains.map((d) => ({
      name: d.name,
      trigger: d.trigger,
      markdown: d.lines.join("\n").trim(),
    })),
  };
}

/** Strips YAML frontmatter (`--- ... ---`), including empty headers or files without trailing body. */
export function stripFrontMatter(markdown: string): {
  readonly frontMatter: Record<string, string>;
  readonly body: string;
} {
  const normalized = markdown.replace(/\r\n/g, "\n");
  const lines = normalized.split("\n");
  if (lines[0] !== "---") {
    return { frontMatter: {}, body: normalized };
  }
  const closingIndex = lines.indexOf("---", 1);
  if (closingIndex < 0) {
    return { frontMatter: {}, body: normalized };
  }
  const frontMatter: Record<string, string> = {};
  for (let i = 1; i < closingIndex; i++) {
    const line = lines[i] ?? "";
    const colon = line.indexOf(":");
    if (colon > 0) {
      const key = line.slice(0, colon).trim();
      const val = line
        .slice(colon + 1)
        .trim()
        .replace(/^["']|["']$/g, "");
      if (key) {
        frontMatter[key] = val;
      }
    }
  }
  return {
    frontMatter,
    body: lines
      .slice(closingIndex + 1)
      .join("\n")
      .replace(/^\n+/, ""),
  };
}

export const WIKILINK_SCHEME = "tacit-page://";

/** Rewrites `[[slug]]` and `[[slug|label]]` outside fenced and inline code blocks into internal page links. */
export function rewriteWikilinks(markdown: string): string {
  const lines = markdown.replace(/\r\n/g, "\n").split("\n");
  let inFence = false;
  return lines
    .map((line) => {
      if (line.trimStart().startsWith("```")) {
        inFence = !inFence;
        return line;
      }
      if (inFence) {
        return line;
      }
      return line
        .split(/(`[^`]*`)/g)
        .map((segment, index) => {
          if (index % 2 === 1) {
            return segment;
          }
          return segment.replace(/\[\[([a-z0-9-]+)(?:\|([^\]]+))?\]\]/g, (_match, slug: string, label?: string) => {
            const text = (label ?? slug).trim();
            return `[${text}](${WIKILINK_SCHEME}${encodeURIComponent(slug)})`;
          });
        })
        .join("");
    })
    .join("\n");
}
