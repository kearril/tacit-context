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

export type PersonaApplyClause = readonly string[];
export type PersonaApplyTags = readonly PersonaApplyClause[];

export interface PersonaRuleItem {
  readonly tags: PersonaApplyTags | null;
  readonly text: string;
  readonly rawMarkdown: string;
}

export interface PersonaSectionBlock {
  readonly heading: string;
  readonly level: 2 | 3;
  readonly rules: readonly PersonaRuleItem[];
  readonly looseMarkdown: string;
}

export interface PersonaDomainSection {
  readonly name: string;
  readonly trigger: string | null;
  readonly markdown: string;
  readonly sections: readonly PersonaSectionBlock[];
}

export interface PersonaSections {
  readonly global: string;
  readonly globalSections: readonly PersonaSectionBlock[];
  readonly domains: readonly PersonaDomainSection[];
  readonly allTags: readonly string[];
}

const APPLY_TAG_PREFIX_RE = /^\{([a-z0-9-]+(?:[,|][a-z0-9-]+)*)\}\s+/i;

/** Parses a leading `{expr} ` tag prefix matching Core's ApplyTags syntax (commas = AND, bars = OR). */
export function parseApplyTags(text: string): { readonly tags: PersonaApplyTags | null; readonly text: string } {
  const match = APPLY_TAG_PREFIX_RE.exec(text);
  if (!match?.[1]) {
    return { tags: null, text };
  }
  const clauses = match[1]
    .toLowerCase()
    .split(",")
    .map((clause) => clause.split("|"));
  return { tags: clauses, text: text.slice(match[0].length) };
}

function parseRulesFromLines(lines: readonly string[]): {
  readonly rules: readonly PersonaRuleItem[];
  readonly looseMarkdown: string;
} {
  const rules: PersonaRuleItem[] = [];
  const looseLines: string[] = [];
  let inFence = false;
  let activeRuleBody: string[] | null = null;
  let activeRuleRaw: string[] | null = null;

  function flushRule() {
    if (!activeRuleBody || !activeRuleRaw) {
      return;
    }
    const { tags, text: firstLine } = parseApplyTags(activeRuleBody[0] ?? "");
    const text = [firstLine, ...activeRuleBody.slice(1)].join("\n").trimEnd();
    const rawMarkdown = activeRuleRaw.join("\n").trimEnd();
    rules.push({ tags, text, rawMarkdown });
    activeRuleBody = null;
    activeRuleRaw = null;
  }

  for (const rawLine of lines) {
    const line = rawLine.trimEnd();
    const trimmedStart = line.trimStart();
    const isFenceToggle = trimmedStart.startsWith("```") || trimmedStart.startsWith("~~~");
    const indented = line.length > 0 && /^\s/.test(line);

    if (activeRuleBody && activeRuleRaw && (indented || (inFence && line.length === 0))) {
      activeRuleBody.push(line.startsWith("  ") ? line.slice(2) : trimmedStart);
      activeRuleRaw.push(line);
      if (isFenceToggle) {
        inFence = !inFence;
      }
      continue;
    }

    if (activeRuleBody) {
      flushRule();
    }

    if (!inFence && line.startsWith("- ")) {
      activeRuleBody = [line.slice(2)];
      activeRuleRaw = [line];
      continue;
    }

    if (isFenceToggle) {
      inFence = !inFence;
    }
    looseLines.push(line);
  }

  flushRule();
  return { rules, looseMarkdown: looseLines.join("\n").trim() };
}

function parseBlocks(lines: readonly string[], headingLevel: 2 | 3): readonly PersonaSectionBlock[] {
  const headingRe = headingLevel === 2 ? /^##\s+(.+?)\s*$/ : /^###\s+(.+?)\s*$/;
  const blocks: { heading: string; lines: string[] }[] = [];
  let current: { heading: string; lines: string[] } | null = null;
  let inFence = false;

  for (const line of lines) {
    const trimmed = line.trimStart();
    if (trimmed.startsWith("```") || trimmed.startsWith("~~~")) {
      inFence = !inFence;
    }
    if (!inFence) {
      const match = headingRe.exec(line);
      if (match?.[1]) {
        current = { heading: match[1].trim(), lines: [] };
        blocks.push(current);
        continue;
      }
    }
    if (!current) {
      if (line.trim().length === 0) {
        continue;
      }
      current = { heading: "", lines: [] };
      blocks.push(current);
    }
    current.lines.push(line);
  }

  return blocks
    .map((block) => {
      const parsed = parseRulesFromLines(block.lines);
      return {
        heading: block.heading,
        level: headingLevel,
        rules: parsed.rules,
        looseMarkdown: parsed.looseMarkdown,
      };
    })
    .filter((block) => block.heading.length > 0 || block.rules.length > 0 || block.looseMarkdown.length > 0);
}

/** Splits persona.md into structured global sections, domain sections, and discovered apply tags. */
export function splitPersona(markdown: string): PersonaSections {
  const lines = markdown.replace(/\r\n/g, "\n").split("\n");
  const globalLines: string[] = [];
  const domains: { name: string; trigger: string | null; lines: string[]; bodyLines: string[] }[] = [];
  let current: { name: string; trigger: string | null; lines: string[]; bodyLines: string[] } | null = null;
  let inFence = false;

  for (const line of lines) {
    if (line.trimStart().startsWith("```")) {
      inFence = !inFence;
    }
    if (!inFence) {
      const match = /^##\s+Domain:\s*(.+?)\s*$/i.exec(line);
      if (match) {
        current = { name: match[1] ?? "", trigger: null, lines: [line], bodyLines: [] };
        domains.push(current);
        continue;
      }
      if (current && /^##\s+/.test(line)) {
        current = null;
      }
    }
    if (current) {
      current.lines.push(line);
      if (current.trigger === null && /^Trigger:\s*/i.test(line.trim())) {
        current.trigger = line
          .trim()
          .replace(/^Trigger:\s*/i, "")
          .trim();
      } else {
        current.bodyLines.push(line);
      }
    } else {
      globalLines.push(line);
    }
  }

  const globalSections = parseBlocks(globalLines, 2);
  const parsedDomains: PersonaDomainSection[] = domains.map((d) => ({
    name: d.name,
    trigger: d.trigger,
    markdown: d.lines.join("\n").trim(),
    sections: parseBlocks(d.bodyLines, 3),
  }));

  const seenTags = new Set<string>();
  const allTags: string[] = [];
  const collectTags = (blocks: readonly PersonaSectionBlock[]) => {
    for (const block of blocks) {
      for (const rule of block.rules) {
        if (!rule.tags) continue;
        for (const clause of rule.tags) {
          for (const tag of clause) {
            if (!seenTags.has(tag)) {
              seenTags.add(tag);
              allTags.push(tag);
            }
          }
        }
      }
    }
  };
  collectTags(globalSections);
  for (const domain of parsedDomains) {
    collectTags(domain.sections);
  }

  return {
    global: globalLines.join("\n").trim(),
    globalSections,
    domains: parsedDomains,
    allTags,
  };
}

/** Matches a rule's apply tags against multi-select client/machine filters (untagged rules always pass). */
export function matchesPersonaFilter(
  tags: PersonaApplyTags | null,
  selectedClients: ReadonlySet<string>,
  selectedMachines: ReadonlySet<string>,
  knownClients: ReadonlySet<string>,
): boolean {
  if (!tags || (selectedClients.size === 0 && selectedMachines.size === 0)) {
    return true;
  }
  return tags.every((clause) =>
    clause.some((rawTag) => {
      const tag = rawTag.toLowerCase();
      if (selectedClients.has(tag) || selectedMachines.has(tag)) {
        return true;
      }
      const isClient = knownClients.has(tag);
      return isClient ? selectedClients.size === 0 : selectedMachines.size === 0;
    }),
  );
}

/** Filters persona sections by selected clients/machines, dropping sections whose rules are all filtered out. */
export function filterPersonaSections(
  sections: readonly PersonaSectionBlock[],
  selectedClients: ReadonlySet<string>,
  selectedMachines: ReadonlySet<string>,
  knownClients: ReadonlySet<string>,
): readonly PersonaSectionBlock[] {
  return sections
    .map((section) => ({
      ...section,
      rules: section.rules.filter((rule) =>
        matchesPersonaFilter(rule.tags, selectedClients, selectedMachines, knownClients),
      ),
    }))
    .filter((section) => section.rules.length > 0 || section.looseMarkdown.length > 0);
}

/** Serializes filtered persona sections back into clean Markdown for clipboard copy. */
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
    if (section.looseMarkdown) {
      chunk.push(section.looseMarkdown);
    }
    if (section.rules.length > 0) {
      chunk.push(section.rules.map((r) => r.rawMarkdown).join("\n"));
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
