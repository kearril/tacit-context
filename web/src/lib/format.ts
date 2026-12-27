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

export interface PersonaApplyTag {
  readonly key: string;
  readonly label: string;
}

export type PersonaApplyClause = readonly PersonaApplyTag[];
export type PersonaApplyTags = readonly PersonaApplyClause[];

export interface PersonaRuleItem {
  readonly tags: PersonaApplyTags | null;
  readonly text: string;
  readonly rawMarkdown: string;
}

export type PersonaBlockItem =
  | { readonly kind: "rules"; readonly rules: readonly PersonaRuleItem[] }
  | { readonly kind: "markdown"; readonly markdown: string };

export interface PersonaSectionBlock {
  readonly heading: string;
  readonly level: 2 | 3;
  readonly items: readonly PersonaBlockItem[];
}

export interface PersonaDomainSection {
  readonly name: string;
  readonly trigger: string | null;
  readonly sections: readonly PersonaSectionBlock[];
}

export interface PersonaSections {
  readonly globalSections: readonly PersonaSectionBlock[];
  readonly domains: readonly PersonaDomainSection[];
  readonly allTags: readonly PersonaApplyTag[];
}

const FENCE_LINE_RE = /^ {0,3}(`{3,}|~{3,})/;
const APPLY_TAG_PREFIX_RE = /^\{([a-z0-9-]+(?:[,|][a-z0-9-]+)*)\}\s+/i;

/** Marks which lines belong to fenced code blocks, matching Core's Markdown.CodeFlags rules. */
function computeCodeFlags(lines: readonly string[]): readonly boolean[] {
  const flags: boolean[] = new Array<boolean>(lines.length);
  let fence: string | null = null;
  for (let i = 0; i < lines.length; i++) {
    const match = FENCE_LINE_RE.exec(lines[i] ?? "");
    if (!match?.[1]) {
      flags[i] = fence !== null;
      continue;
    }
    const marker = match[1];
    if (fence === null) {
      fence = marker;
    } else if (marker[0] === fence[0] && marker.length >= fence.length) {
      fence = null;
    }
    flags[i] = true;
  }
  return flags;
}

/** Parses a leading `{expr} ` tag prefix matching Core's ApplyTags syntax (commas = AND, bars = OR). */
export function parseApplyTags(text: string): { readonly tags: PersonaApplyTags | null; readonly text: string } {
  const match = APPLY_TAG_PREFIX_RE.exec(text);
  if (!match?.[1]) {
    return { tags: null, text };
  }
  const clauses: PersonaApplyClause[] = match[1].split(",").map((clause) =>
    clause.split("|").map((raw) => ({
      key: raw.toLowerCase(),
      label: raw,
    })),
  );
  return { tags: clauses, text: text.slice(match[0].length) };
}

function parseSectionItems(
  lines: readonly string[],
  inCode: readonly boolean[],
  from: number,
  to: number,
  skipLine: number | null = null,
): readonly PersonaBlockItem[] {
  const items: PersonaBlockItem[] = [];
  let pendingRules: PersonaRuleItem[] = [];
  let pendingMarkdown: string[] = [];
  let activeRuleBody: string[] | null = null;
  let activeRuleRaw: string[] | null = null;

  function flushMarkdown() {
    const md = pendingMarkdown.join("\n").trim();
    if (md.length > 0) {
      items.push({ kind: "markdown", markdown: md });
    }
    pendingMarkdown = [];
  }

  function flushRulesGroup() {
    if (pendingRules.length > 0) {
      items.push({ kind: "rules", rules: pendingRules });
      pendingRules = [];
    }
  }

  function flushActiveRule() {
    if (!activeRuleBody || !activeRuleRaw) {
      return;
    }
    const { tags, text: firstLine } = parseApplyTags((activeRuleBody[0] ?? "").trimStart());
    const text = [firstLine, ...activeRuleBody.slice(1)].join("\n").trimEnd();
    const rawMarkdown = activeRuleRaw.join("\n").trimEnd();
    pendingRules.push({ tags, text, rawMarkdown });
    activeRuleBody = null;
    activeRuleRaw = null;
  }

  for (let i = from; i < to; i++) {
    if (i === skipLine) {
      continue;
    }
    const line = (lines[i] ?? "").trimEnd();
    const isCode = inCode[i] ?? false;
    const indented = line.length > 0 && /^\s/.test(line);

    if (activeRuleBody && activeRuleRaw) {
      if (indented) {
        activeRuleBody.push(line.startsWith("  ") ? line.slice(2) : line.trimStart());
        activeRuleRaw.push(line);
        continue;
      }
      if (line.length === 0) {
        if (isCode) {
          activeRuleBody.push("");
          activeRuleRaw.push("");
          continue;
        }
        // Keep blank lines inside multi-paragraph rules when followed by an indented continuation line.
        let nextNonEmpty = i + 1;
        while (nextNonEmpty < to && (nextNonEmpty === skipLine || (lines[nextNonEmpty] ?? "").trim().length === 0)) {
          nextNonEmpty++;
        }
        if (nextNonEmpty < to && /^\s/.test(lines[nextNonEmpty] ?? "")) {
          activeRuleBody.push("");
          activeRuleRaw.push("");
          continue;
        }
        flushActiveRule();
        continue;
      }
      flushActiveRule();
    }

    if (!isCode && line.startsWith("- ")) {
      flushMarkdown();
      activeRuleBody = [line.slice(2)];
      activeRuleRaw = [line];
      continue;
    }

    if (line.length > 0 || pendingMarkdown.length > 0) {
      if (line.length > 0) {
        flushRulesGroup();
      }
      pendingMarkdown.push(line);
    }
  }

  flushActiveRule();
  flushRulesGroup();
  flushMarkdown();
  return items;
}

function parseSubsectionBlocks(
  lines: readonly string[],
  inCode: readonly boolean[],
  from: number,
  to: number,
  headingLevel: 2 | 3,
  skipLine: number | null = null,
): readonly PersonaSectionBlock[] {
  const prefix = `${"#".repeat(headingLevel)} `;
  const headings: { readonly line: number; readonly heading: string }[] = [];
  for (let i = from; i < to; i++) {
    if (i === skipLine || inCode[i]) {
      continue;
    }
    const raw = lines[i] ?? "";
    if (raw.startsWith(prefix)) {
      headings.push({ line: i, heading: raw.slice(prefix.length).trim() });
    }
  }

  const blocks: PersonaSectionBlock[] = [];
  const preambleEnd = headings[0]?.line ?? to;
  const preambleItems = parseSectionItems(lines, inCode, from, preambleEnd, skipLine);
  if (preambleItems.length > 0) {
    blocks.push({ heading: "", level: headingLevel, items: preambleItems });
  }

  for (let k = 0; k < headings.length; k++) {
    const h = headings[k];
    if (!h) continue;
    const end = headings[k + 1]?.line ?? to;
    blocks.push({
      heading: h.heading,
      level: headingLevel,
      items: parseSectionItems(lines, inCode, h.line + 1, end, skipLine),
    });
  }

  return blocks;
}

/** Splits persona.md into structured global sections, domain sections, and discovered apply tags. */
export function splitPersona(markdown: string): PersonaSections {
  const lines = markdown
    .replace(/^\uFEFF/, "")
    .replace(/\r\n/g, "\n")
    .split("\n");
  const inCode = computeCodeFlags(lines);

  const topHeadings: { readonly line: number; readonly name: string }[] = [];
  for (let i = 0; i < lines.length; i++) {
    if (!inCode[i] && (lines[i] ?? "").startsWith("## ")) {
      topHeadings.push({ line: i, name: (lines[i] ?? "").slice(3).trim() });
    }
  }

  const globalSections: PersonaSectionBlock[] = [];
  const domains: PersonaDomainSection[] = [];

  const preambleEnd = topHeadings[0]?.line ?? lines.length;
  const preambleItems = parseSectionItems(lines, inCode, 0, preambleEnd);
  if (preambleItems.length > 0) {
    globalSections.push({ heading: "", level: 2, items: preambleItems });
  }

  for (let k = 0; k < topHeadings.length; k++) {
    const top = topHeadings[k];
    if (!top) continue;
    const from = top.line + 1;
    const to = topHeadings[k + 1]?.line ?? lines.length;

    const domainMatch = /^Domain:\s*(.+?)\s*$/i.exec(top.name);
    if (domainMatch?.[1]) {
      let firstSubHeading = to;
      for (let i = from; i < to; i++) {
        if (!inCode[i] && (lines[i] ?? "").startsWith("### ")) {
          firstSubHeading = i;
          break;
        }
      }
      // Match Core PersonaText.cs: Trigger must be the first non-empty line right under the Domain heading.
      let triggerLine: number | null = null;
      let trigger: string | null = null;
      for (let i = from; i < firstSubHeading; i++) {
        if (inCode[i]) continue;
        const trimmed = (lines[i] ?? "").trim();
        if (trimmed.length === 0) continue;
        if (/^Trigger:\s*/i.test(trimmed)) {
          triggerLine = i;
          trigger = trimmed.replace(/^Trigger:\s*/i, "").trim();
        }
        break;
      }

      domains.push({
        name: domainMatch[1].trim(),
        trigger,
        sections: parseSubsectionBlocks(lines, inCode, from, to, 3, triggerLine),
      });
    } else {
      globalSections.push({
        heading: top.name,
        level: 2,
        items: parseSectionItems(lines, inCode, from, to),
      });
    }
  }

  const seenTagKeys = new Set<string>();
  const allTags: PersonaApplyTag[] = [];
  const collectTags = (blocks: readonly PersonaSectionBlock[]) => {
    for (const block of blocks) {
      for (const item of block.items) {
        if (item.kind !== "rules") continue;
        for (const rule of item.rules) {
          if (!rule.tags) continue;
          for (const clause of rule.tags) {
            for (const tag of clause) {
              if (!seenTagKeys.has(tag.key)) {
                seenTagKeys.add(tag.key);
                allTags.push(tag);
              }
            }
          }
        }
      }
    }
  };
  collectTags(globalSections);
  for (const domain of domains) {
    collectTags(domain.sections);
  }

  return { globalSections, domains, allTags };
}

/** Matches a rule's apply tags against multi-select client/machine filters (untagged rules always pass). */
function matchesPersonaFilter(
  tags: PersonaApplyTags | null,
  selectedClients: ReadonlySet<string>,
  selectedMachines: ReadonlySet<string>,
  knownClients: ReadonlySet<string>,
): boolean {
  if (!tags || (selectedClients.size === 0 && selectedMachines.size === 0)) {
    return true;
  }
  return tags.every((clause) =>
    clause.some((tag) => {
      if (selectedClients.has(tag.key) || selectedMachines.has(tag.key)) {
        return true;
      }
      const isClient = knownClients.has(tag.key);
      return isClient ? selectedClients.size === 0 : selectedMachines.size === 0;
    }),
  );
}

/** Filters persona sections by selected clients/machines while preserving block ordering. */
export function filterPersonaSections(
  sections: readonly PersonaSectionBlock[],
  selectedClients: ReadonlySet<string>,
  selectedMachines: ReadonlySet<string>,
  knownClients: ReadonlySet<string>,
): readonly PersonaSectionBlock[] {
  const hasFilters = selectedClients.size > 0 || selectedMachines.size > 0;
  return sections
    .map((section) => {
      const nextItems: PersonaBlockItem[] = [];
      for (const item of section.items) {
        if (item.kind === "markdown") {
          nextItems.push(item);
          continue;
        }
        const rules = hasFilters
          ? item.rules.filter((rule) =>
              matchesPersonaFilter(rule.tags, selectedClients, selectedMachines, knownClients),
            )
          : item.rules;
        if (rules.length > 0) {
          nextItems.push({ kind: "rules", rules });
        }
      }
      return { ...section, items: nextItems };
    })
    .filter((section) => section.items.length > 0);
}

/** Serializes filtered persona sections back into clean Markdown in original order for clipboard copy. */
export function serializePersonaSections(
  sections: readonly PersonaSectionBlock[],
  domain?: { readonly name: string; readonly trigger: string | null },
): string {
  const parts: string[] = [];
  if (domain) {
    const headerLines = [`## Domain: ${domain.name}`];
    if (domain.trigger) {
      headerLines.push(`Trigger: ${domain.trigger}`);
    }
    parts.push(headerLines.join("\n"));
  }
  for (const section of sections) {
    const chunk: string[] = [];
    if (section.heading) {
      chunk.push(`${"#".repeat(section.level)} ${section.heading}`);
    }
    for (const item of section.items) {
      if (item.kind === "markdown") {
        chunk.push(item.markdown);
      } else if (item.rules.length > 0) {
        chunk.push(item.rules.map((r) => r.rawMarkdown).join("\n"));
      }
    }
    if (chunk.length > 0) {
      parts.push(chunk.join("\n"));
    }
  }
  return parts.join("\n\n").trim();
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

export interface MarkdownHeading {
  readonly index: number;
  readonly line: number;
  readonly level: 2 | 3;
  readonly text: string;
}

function cleanHeadingDisplayText(raw: string): string {
  return raw
    .replace(/\s+#+\s*$/, "")
    .replace(/\[\[([a-z0-9][a-z0-9-]*)(?:\|([^\]]+))?\]\]/g, (_m, slug: string, label?: string) =>
      (label ?? slug).trim(),
    )
    .replace(/\[([^\]]+)\]\([^)]+\)/g, "$1")
    .replace(/`([^`]+)`/g, "$1")
    .replace(/[*_~]+/g, "")
    .trim();
}

/** Extracts `##` and `###` headings outside fenced code blocks with 1-indexed line numbers matching remark AST positions. */
export function extractMarkdownHeadings(markdown: string): readonly MarkdownHeading[] {
  const lines = markdown
    .replace(/^\uFEFF/, "")
    .replace(/\r\n/g, "\n")
    .split("\n");
  const inCode = computeCodeFlags(lines);
  const headings: MarkdownHeading[] = [];
  for (let i = 0; i < lines.length; i++) {
    if (inCode[i]) {
      continue;
    }
    const line = lines[i] ?? "";
    const match = /^(#{2,3})\s+(.+)$/.exec(line);
    if (!match?.[1] || !match[2]) {
      continue;
    }
    const text = cleanHeadingDisplayText(match[2]);
    if (!text) {
      continue;
    }
    headings.push({
      index: headings.length,
      line: i + 1,
      level: match[1].length as 2 | 3,
      text,
    });
  }
  return headings;
}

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

// Matches Core Markdown.InlineCode (`(`+).+?\1`) before wikilinks so multi-backtick spans stay untouched.
const INLINE_CODE_OR_WIKILINK_RE = /(`+).+?\1|\[\[([a-z0-9][a-z0-9-]*)(?:\|([^\]]+))?\]\]/g;

/** Rewrites `[[slug]]` and `[[slug|label]]` outside fenced and inline code blocks into internal page links. */
export function rewriteWikilinks(markdown: string): string {
  const lines = markdown.replace(/\r\n/g, "\n").split("\n");
  const inCode = computeCodeFlags(lines);
  return lines
    .map((line, i) => {
      if (inCode[i]) {
        return line;
      }
      return line.replace(
        INLINE_CODE_OR_WIKILINK_RE,
        (match, _backticks: string | undefined, slug: string | undefined, label: string | undefined) => {
          if (!slug) {
            return match;
          }
          const text = (label ?? slug).trim();
          return `[${text}](${WIKILINK_SCHEME}${encodeURIComponent(slug)})`;
        },
      );
    })
    .join("\n");
}
