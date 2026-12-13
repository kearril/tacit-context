// Reading the memory files the service hands over as text: a page's or workstream's header and sections, the persona's
// parts, a workstream's log and a transcript's lines. The service checks their format when they are written; these
// readers still take a hand-edited file as it comes and show what they can.

/** A file split into its YAML header (only `key: value` lines, which is all memory files use) and its body. */
interface Fronted {
  readonly fields: ReadonlyMap<string, string>;
  readonly body: string;
}

function splitFrontMatter(text: string): Fronted {
  const match = /^---\r?\n([\s\S]*?)\r?\n---[ \t]*(?:\r?\n|$)/.exec(text);
  if (!match) {
    return { fields: new Map(), body: text };
  }
  const fields = new Map<string, string>();
  for (const line of (match[1] ?? "").split(/\r?\n/)) {
    const pair = /^([A-Za-z][\w-]*):\s*(.*)$/.exec(line);
    if (pair?.[1] !== undefined) {
      fields.set(pair[1], unquote((pair[2] ?? "").trim()));
    }
  }
  return { fields, body: text.slice(match[0].length) };
}

function unquote(value: string): string {
  return /^(["']).*\1$/.test(value) ? value.slice(1, -1) : value;
}

/** A `## ` section of a body; `heading` is null for what comes before the first one. */
interface Section {
  readonly heading: string | null;
  readonly body: string;
}

/** Splits a body at a heading level, leaving headings inside fenced code alone. */
function splitSections(body: string, level: 2 | 3 = 2): Section[] {
  const marker = "#".repeat(level) + " ";
  const sections: { heading: string | null; lines: string[] }[] = [{ heading: null, lines: [] }];
  let fence: string | null = null;
  for (const line of body.split(/\r?\n/)) {
    const opens = /^\s*(```|~~~)/.exec(line)?.[1];
    if (opens !== undefined) {
      fence = fence === null ? opens : fence === opens ? null : fence;
    }
    if (fence === null && line.startsWith(marker)) {
      sections.push({ heading: line.slice(marker.length).trim(), lines: [] });
    } else {
      sections.at(-1)?.lines.push(line);
    }
  }
  return sections
    .map(({ heading, lines }) => ({ heading, body: lines.join("\n").trim() }))
    .filter((section) => section.heading !== null || section.body !== "");
}

/** A rule's scope: the `{expr}` prefix, as AND clauses of OR choices (`{a,b|c}` is a AND (b OR c)). */
export type Scope = readonly (readonly string[])[];

export interface Rule {
  readonly scope: Scope | null;
  readonly text: string;
}

const SCOPE = /^\{([a-z0-9-]+(?:[,|][a-z0-9-]+)*)\}\s+/i;

/** One list item's text, without its scope prefix. */
function ruleOf(item: string): Rule {
  const match = SCOPE.exec(item);
  if (!match?.[1]) {
    return { scope: null, text: item };
  }
  return {
    scope: match[1].split(",").map((clause) => clause.split("|")),
    text: item.slice(match[0].length),
  };
}

/**
 * The items of a markdown list, each with its continuation lines (indented, or a code block under it); text that is
 * not a list item becomes an item of its own, so a hand-edited section still shows everything.
 */
function listItems(body: string): string[] {
  const items: string[][] = [];
  let loose: string[] | null = null;
  for (const line of body.split("\n")) {
    const item = /^[-*+]\s+(.*)$/.exec(line);
    if (item) {
      loose = null;
      items.push([item[1] ?? ""]);
    } else if (line.trim() === "") {
      items.at(-1)?.push("");
      loose = null;
    } else if (/^\s/.test(line) && items.length > 0 && loose === null) {
      items.at(-1)?.push(line.replace(/^ {1,4}/, ""));
    } else {
      if (loose === null) {
        loose = [];
        items.push(loose);
      }
      loose.push(line);
    }
  }
  return items.map((lines) => lines.join("\n").trim()).filter((item) => item !== "");
}

/** The four parts of the persona every agent reads, named as in persona.md. */
const PERSONA_PARTS = ["Must", "Defaults", "About me", "Capabilities"] as const;

export interface PersonaPart {
  readonly name: string;
  readonly rules: readonly Rule[];
}

export interface Domain {
  readonly name: string;
  readonly trigger: string | null;
  readonly parts: readonly PersonaPart[];
}

export interface Persona {
  /** The standing parts, in the order of PERSONA_PARTS, then any other section the file has. */
  readonly parts: readonly PersonaPart[];
  readonly domains: readonly Domain[];
}

export function parsePersona(text: string): Persona {
  const parts: PersonaPart[] = [];
  const domains: Domain[] = [];
  for (const section of splitSections(splitFrontMatter(text).body)) {
    if (section.heading === null) {
      continue;
    }
    const domain = /^Domain:\s*(.+)$/i.exec(section.heading)?.[1];
    if (domain === undefined) {
      parts.push({ name: section.heading, rules: listItems(section.body).map(ruleOf) });
      continue;
    }
    const trigger = /^Trigger:\s*(.*)$/im.exec(section.body);
    const rest = trigger ? section.body.replace(trigger[0], "") : section.body;
    domains.push({
      name: domain.trim(),
      trigger: trigger?.[1]?.trim() || null,
      parts: splitSections(rest, 3)
        .filter((part) => part.heading !== null)
        .map((part) => ({ name: part.heading ?? "", rules: listItems(part.body).map(ruleOf) })),
    });
  }
  const rank = (name: string) => {
    const at = PERSONA_PARTS.findIndex((part) => part.toLowerCase() === name.toLowerCase());
    return at === -1 ? PERSONA_PARTS.length : at;
  };
  return { parts: parts.sort((a, b) => rank(a.name) - rank(b.name)), domains };
}

export const WORKSTREAM_STATUSES = ["active", "paused", "done"] as const;
export type WorkstreamStatus = (typeof WORKSTREAM_STATUSES)[number];

export function isWorkstreamStatus(value: string): value is WorkstreamStatus {
  return (WORKSTREAM_STATUSES as readonly string[]).includes(value);
}

export interface LogEntry {
  readonly date: string | null;
  readonly machine: string | null;
  readonly text: string;
}

/** A workstream's `## Log`, newest first; a line not written by `tacit ws update --log` keeps its whole text. */
function parseLog(body: string): LogEntry[] {
  return listItems(body)
    .map((item) => {
      const match = /^(\d{4}-\d{2}-\d{2})(?:\s+\(([^)]+)\))?:?\s*([\s\S]*)$/.exec(item);
      return match
        ? { date: match[1] ?? null, machine: match[2] ?? null, text: match[3] ?? "" }
        : { date: null, machine: null, text: item };
    })
    .reverse();
}

interface Workstream {
  readonly status: string | null;
  readonly summary: string | null;
  readonly sections: readonly Section[];
  readonly log: readonly LogEntry[];
}

export function parseWorkstream(text: string): Workstream {
  const { fields, body } = splitFrontMatter(text);
  const sections = splitSections(body);
  const log = sections.find((section) => section.heading?.toLowerCase() === "log");
  return {
    status: fields.get("status") ?? null,
    summary: fields.get("summary") || null,
    sections: sections.filter((section) => section !== log && section.heading !== null),
    log: log ? parseLog(log.body) : [],
  };
}

/** A page's body, without its header; the header's fields come from the page list. */
export function pageBody(text: string): string {
  return splitFrontMatter(text).body;
}

/** One line of a transcript, numbered from 1 as the service counts them. */
export type TranscriptLine =
  | {
      readonly line: number;
      readonly role: "meta";
      readonly at: string | null;
      readonly title: string | null;
      readonly cwd: string | null;
    }
  | { readonly line: number; readonly role: "user" | "assistant"; readonly at: string | null; readonly text: string }
  | { readonly line: number; readonly role: "tool"; readonly at: string | null; readonly summary: string };

export function parseTranscriptLine(json: string, line: number): TranscriptLine | null {
  let value: unknown;
  try {
    value = JSON.parse(json);
  } catch {
    return null;
  }
  if (typeof value !== "object" || value === null) {
    return null;
  }
  const record = value as Record<string, unknown>;
  const at = typeof record.ts === "string" ? record.ts : null;
  if (record.role === "meta") {
    return {
      line,
      role: "meta",
      at,
      title: typeof record.title === "string" ? record.title : null,
      cwd: typeof record.cwd === "string" ? record.cwd : null,
    };
  }
  if ((record.role === "user" || record.role === "assistant") && typeof record.text === "string") {
    return { line, role: record.role, at, text: record.text };
  }
  if (record.role === "tool" && typeof record.summary === "string") {
    return { line, role: "tool", at, summary: record.summary };
  }
  return null;
}

/** A passage of markdown as plain words for a short excerpt: headings, code marks, list marks and table rules dropped. */
export function plainExcerpt(markdown: string): string {
  return markdown
    .split("\n")
    .map((line) => line.trim())
    .filter(
      (line) => line !== "" && !/^#{1,6}\s/.test(line) && !/^\|?[\s:|-]+\|?$/.test(line) && !/^(```|~~~)/.test(line),
    )
    .map((line) => {
      const words = line
        .replace(/\[\[[^\]|]+\|([^\]]+)\]\]/g, "$1")
        .replace(/\[\[([^\]]+)\]\]/g, "$1")
        .replace(/[`*_]+/g, "")
        .replace(/^([-*+]|\d+\.)\s+(\[[ x]\]\s+)?/i, "")
        .replace(/^>\s?/, "");
      return words.startsWith("|")
        ? words
            .split("|")
            .map((cell) => cell.trim())
            .filter((cell) => cell !== "")
            .join(" · ")
        : words;
    })
    .join(" ");
}

/**
 * The words of a query to mark in what it found: each word as typed, and for a run of Chinese, also each pair of
 * characters in it, since a search finds a phrase by its parts.
 */
export function markedWords(query: string): string[] {
  const words = new Set<string>();
  for (const word of query.split(/\s+/).filter((word) => word !== "")) {
    words.add(word);
    for (const run of word.match(/\p{Script=Han}{3,}/gu) ?? []) {
      for (let i = 0; i + 2 <= run.length; i++) {
        words.add(run.slice(i, i + 2));
      }
    }
  }
  // Longest first, so a whole word wins over its parts where both match.
  return [...words].sort((a, b) => b.length - a.length);
}
