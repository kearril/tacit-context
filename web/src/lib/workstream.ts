import { computeCodeFlags } from "@/lib/markdown";

export interface WorkstreamLogEntry {
  readonly date: string;
  readonly machine: string | null;
  readonly text: string;
}

export type WorkstreamLogBlock =
  | { readonly kind: "entries"; readonly entries: readonly WorkstreamLogEntry[] }
  | { readonly kind: "markdown"; readonly markdown: string };

export interface WorkstreamSection {
  readonly heading: string;
  readonly kind: "state" | "log" | "references" | "default";
  readonly markdown: string;
  readonly logBlocks?: readonly WorkstreamLogBlock[];
  readonly referenceSlugs?: readonly string[];
}

const LOG_ENTRY_RE = /^-\s+(\d{4}-\d{2}-\d{2})(?:\s*\(([^)]+)\))?:\s*(.*)$/;
// Matches Core Markdown.IsSlug: lowercase alphanumerics and hyphens, starting with [a-z0-9].
const PURE_WIKILINK_BULLET_RE = /^\s*[-*+]\s+\[\[([a-z0-9][a-z0-9-]*)(?:\|[^\]]+)?\]\]\s*$/;

function parseWorkstreamLogBlocks(
  lines: readonly string[],
  inCode: readonly boolean[],
  from: number,
  to: number,
): readonly WorkstreamLogBlock[] {
  const blocks: WorkstreamLogBlock[] = [];
  let pendingEntries: WorkstreamLogEntry[] = [];
  let pendingMarkdown: string[] = [];
  let activeEntry: { date: string; machine: string | null; lines: string[] } | null = null;

  function flushMarkdown() {
    const md = pendingMarkdown.join("\n").trim();
    if (md.length > 0) {
      blocks.push({ kind: "markdown", markdown: md });
    }
    pendingMarkdown = [];
  }

  function flushEntries() {
    if (pendingEntries.length > 0) {
      blocks.push({ kind: "entries", entries: pendingEntries });
      pendingEntries = [];
    }
  }

  function flushActiveEntry() {
    if (!activeEntry) return;
    pendingEntries.push({
      date: activeEntry.date,
      machine: activeEntry.machine,
      text: activeEntry.lines.join("\n").trim(),
    });
    activeEntry = null;
  }

  for (let i = from; i < to; i++) {
    const line = (lines[i] ?? "").trimEnd();
    const isCode = inCode[i] ?? false;
    const indented = line.length > 0 && /^\s/.test(line);

    if (activeEntry) {
      if (indented) {
        activeEntry.lines.push(line.startsWith("  ") ? line.slice(2) : line.trimStart());
        continue;
      }
      if (line.length === 0) {
        if (isCode) {
          activeEntry.lines.push("");
          continue;
        }
        let nextNonEmpty = i + 1;
        while (nextNonEmpty < to && (lines[nextNonEmpty] ?? "").trim().length === 0) {
          nextNonEmpty++;
        }
        if (nextNonEmpty < to && /^\s/.test(lines[nextNonEmpty] ?? "")) {
          activeEntry.lines.push("");
          continue;
        }
        flushActiveEntry();
        continue;
      }
      flushActiveEntry();
    }

    if (!isCode) {
      const match = LOG_ENTRY_RE.exec(line);
      if (match?.[1]) {
        flushMarkdown();
        activeEntry = {
          date: match[1],
          machine: match[2]?.trim() || null,
          lines: [match[3] ?? ""],
        };
        continue;
      }
    }

    if (line.length > 0 || pendingMarkdown.length > 0) {
      if (line.length > 0) {
        flushEntries();
      }
      pendingMarkdown.push(line);
    }
  }

  flushActiveEntry();
  flushEntries();
  flushMarkdown();
  return blocks;
}

function extractPureWikilinkSlugs(
  lines: readonly string[],
  inCode: readonly boolean[],
  from: number,
  to: number,
): readonly string[] | undefined {
  const slugs: string[] = [];
  for (let i = from; i < to; i++) {
    const line = lines[i] ?? "";
    if (line.trim().length === 0) continue;
    if (inCode[i]) {
      return undefined;
    }
    const match = PURE_WIKILINK_BULLET_RE.exec(line);
    if (!match?.[1]) {
      return undefined;
    }
    slugs.push(match[1]);
  }
  return slugs.length > 0 ? slugs : undefined;
}

/** Splits a frontmatter-stripped workstream body into typed top-level `##` sections. */
export function splitWorkstreamBody(body: string): readonly WorkstreamSection[] {
  const lines = body
    .replace(/^\uFEFF/, "")
    .replace(/\r\n/g, "\n")
    .split("\n");
  const inCode = computeCodeFlags(lines);

  const headings: { readonly line: number; readonly heading: string }[] = [];
  for (let i = 0; i < lines.length; i++) {
    if (!inCode[i] && (lines[i] ?? "").startsWith("## ")) {
      headings.push({ line: i, heading: (lines[i] ?? "").slice(3).trim() });
    }
  }

  const sections: WorkstreamSection[] = [];
  const preambleEnd = headings[0]?.line ?? lines.length;
  const preamble = lines.slice(0, preambleEnd).join("\n").trim();
  if (preamble.length > 0) {
    sections.push({
      heading: "",
      kind: "default",
      markdown: preamble,
    });
  }

  for (let k = 0; k < headings.length; k++) {
    const h = headings[k];
    if (!h) continue;
    const from = h.line + 1;
    const to = headings[k + 1]?.line ?? lines.length;
    const markdown = lines.slice(from, to).join("\n").trim();
    const lower = h.heading.toLowerCase();
    const kind: WorkstreamSection["kind"] =
      lower === "state" ? "state" : lower === "log" ? "log" : lower === "references" ? "references" : "default";

    sections.push({
      heading: h.heading,
      kind,
      markdown,
      logBlocks: kind === "log" ? parseWorkstreamLogBlocks(lines, inCode, from, to) : undefined,
      referenceSlugs: kind === "references" ? extractPureWikilinkSlugs(lines, inCode, from, to) : undefined,
    });
  }

  return sections;
}
