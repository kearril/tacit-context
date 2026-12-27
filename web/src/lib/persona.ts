import { computeCodeFlags } from "@/lib/markdown";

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

const APPLY_TAG_PREFIX_RE = /^\{([a-z0-9-]+(?:[,|][a-z0-9-]+)*)\}\s+/i;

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
