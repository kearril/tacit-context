import { describe, expect, it } from "bun:test";
import { dateKey, isNewerVersion, normalizeDayKey, shiftDateKey } from "./format";
import { highlightCode } from "./highlight";
import { extractMarkdownHeadings, rewriteWikilinks, stripFrontMatter } from "./markdown";
import { isLikelyInlineMath } from "./math";
import { filterPersonaSections, parseApplyTags, serializePersonaSections, splitPersona } from "./persona";
import { splitWorkstreamBody } from "./workstream";

describe("format utilities", () => {
  it("splits persona.md into global rules and domain entries with triggers", () => {
    const md = [
      "## Must",
      "- Be concise.",
      "",
      "## Domain: network-proxy",
      "Trigger: When configuring proxy routes",
      "### Defaults",
      "- Verify TLS.",
      "",
      "## Domain: frontend-design",
      "Trigger: When building web UI",
      "### Defaults",
      "- Avoid nested cards.",
    ].join("\n");

    const parsed = splitPersona(md);
    expect(serializePersonaSections(parsed.globalSections)).toContain("Be concise.");
    expect(parsed.domains).toHaveLength(2);
    expect(parsed.domains[0]?.name).toBe("network-proxy");
    expect(parsed.domains[0]?.trigger).toBe("When configuring proxy routes");
    expect(parsed.domains[1]?.name).toBe("frontend-design");
    expect(serializePersonaSections(parsed.domains[1]?.sections ?? [])).toContain("Avoid nested cards.");
  });

  it("parses persona apply tags, preserves block order, handles multi-paragraph/fence edge cases and filters cleanly", () => {
    expect(parseApplyTags("{claude} Use concise replies.")).toEqual({
      tags: [[{ key: "claude", label: "claude" }]],
      text: "Use concise replies.",
    });
    expect(parseApplyTags("{Dev-Box,claude|codex} Run checks.")).toEqual({
      tags: [
        [{ key: "dev-box", label: "Dev-Box" }],
        [
          { key: "claude", label: "claude" },
          { key: "codex", label: "codex" },
        ],
      ],
      text: "Run checks.",
    });
    expect(parseApplyTags('{"foo": "bar"} stays untagged.')).toEqual({
      tags: null,
      text: '{"foo": "bar"} stays untagged.',
    });

    const md = [
      "## Must",
      "- Always verify tests.",
      "-  {claude} Multi-paragraph rule line 1.",
      "",
      "  Multi-paragraph rule line 2.",
      "### Sub-heading stays in place",
      "- {codex} Use Codex sandbox.",
      "- {dev-box} Sync local mirror.",
      "- {workstation,claude} Open desktop viewer.",
      "",
      "## Domain: fenced-check",
      "~~~md",
      "## Domain: fake-inside-tilde-fence",
      "Trigger: fake-trigger-in-code",
      "~~~",
      "### Notes",
      "- Keep fence parsing aligned.",
    ].join("\n");

    const parsed = splitPersona(md);
    expect(parsed.domains).toHaveLength(1);
    expect(parsed.domains[0]?.name).toBe("fenced-check");
    expect(parsed.domains[0]?.trigger).toBeNull();

    const knownClients = new Set(["claude", "codex"]);

    const claudeOnly = filterPersonaSections(parsed.globalSections, new Set(["claude"]), new Set(), knownClients);
    const claudeMd = serializePersonaSections(claudeOnly);
    expect(claudeMd).toContain("Always verify tests.");
    expect(claudeMd).toContain("Multi-paragraph rule line 1.");
    expect(claudeMd).toContain("Multi-paragraph rule line 2.");
    expect(claudeMd).toContain("Sync local mirror.");
    expect(claudeMd).toContain("Open desktop viewer.");
    expect(claudeMd).not.toContain("Use Codex sandbox.");
    // Verify original order: Must rule precedes sub-heading which precedes dev-box rule
    expect(claudeMd.indexOf("Multi-paragraph rule line 2.")).toBeLessThan(
      claudeMd.indexOf("### Sub-heading stays in place"),
    );
    expect(claudeMd.indexOf("### Sub-heading stays in place")).toBeLessThan(claudeMd.indexOf("Sync local mirror."));

    const codexOnly = filterPersonaSections(parsed.globalSections, new Set(["codex"]), new Set(), knownClients);
    const codexMd = serializePersonaSections(codexOnly);
    expect(codexMd).not.toContain("Multi-paragraph rule line 1.");
    expect(codexMd).not.toContain("Multi-paragraph rule line 2.");

    const devBoxAndClaude = filterPersonaSections(
      parsed.globalSections,
      new Set(["claude"]),
      new Set(["dev-box"]),
      knownClients,
    );
    const combinedMd = serializePersonaSections(devBoxAndClaude);
    expect(combinedMd).toContain("Always verify tests.");
    expect(combinedMd).toContain("Multi-paragraph rule line 1.");
    expect(combinedMd).toContain("Sync local mirror.");
    expect(combinedMd).not.toContain("Open desktop viewer.");
    expect(combinedMd).not.toContain("Use Codex sandbox.");
  });

  it("strips YAML frontmatter cleanly including empty headers and header-only files", () => {
    const md = '---\ntitle: "Cache Choice"\nsummary: Pick SQLite\nupdated: 2026-11-02\n---\n\nBody line.\n';
    const result = stripFrontMatter(md);
    expect(result.frontMatter.title).toBe("Cache Choice");
    expect(result.frontMatter.updated).toBe("2026-11-02");
    expect(result.body).toBe("Body line.\n");

    const empty = stripFrontMatter("---\n---\nBody only.");
    expect(empty.frontMatter).toEqual({});
    expect(empty.body).toBe("Body only.");

    const headerOnly = stripFrontMatter("---\nstatus: paused\n---");
    expect(headerOnly.frontMatter.status).toBe("paused");
    expect(headerOnly.body).toBe("");
  });

  it("rewrites wikilinks outside inline and fenced code blocks", () => {
    const md = [
      "See [[cache-choice]] and [[db-pool|DB Pool]].",
      "Keep `[[inline-ignored]]`, ``[[double-ignored]]``, [[-bad-slug]] and [[Upper-Case]] intact.",
      "```md",
      "[[fenced-ignored]]",
      "```",
      "~~~md",
      "[[tilde-ignored]]",
      "~~~",
    ].join("\n");

    const out = rewriteWikilinks(md);
    expect(out).toContain("[cache-choice](tacit-page://cache-choice)");
    expect(out).toContain("[DB Pool](tacit-page://db-pool)");
    expect(out).toContain("`[[inline-ignored]]`");
    expect(out).toContain("``[[double-ignored]]``");
    expect(out).toContain("[[-bad-slug]]");
    expect(out).toContain("[[Upper-Case]]");
    expect(out).toContain("[[fenced-ignored]]");
    expect(out).toContain("[[tilde-ignored]]");
  });

  it("splits workstream sections, parses timeline log entries, and detects pure wikilink References", () => {
    const body = [
      "## Background",
      "Core project context.",
      "",
      "## State",
      "Working on [[cache-choice]].",
      "",
      "## Log",
      "- 2026-11-01 (workstation): Initialized repository.",
      "  Added baseline checks.",
      "- 2026-11-03: Completed migration.",
      "Additional unformatted note.",
      "```md",
      "## Fake Heading Inside Fence",
      "```",
      "",
      "## References",
      "- [[cache-choice]]",
      "- [[deploy-notes|Deploy Guide]]",
    ].join("\n");

    const sections = splitWorkstreamBody(body);
    expect(sections.map((s) => s.kind)).toEqual(["default", "state", "log", "references"]);
    expect(sections[1]?.heading).toBe("State");
    expect(sections[3]?.referenceSlugs).toEqual(["cache-choice", "deploy-notes"]);

    const logBlocks = sections[2]?.logBlocks ?? [];
    expect(logBlocks).toHaveLength(2);
    expect(logBlocks[0]).toEqual({
      kind: "entries",
      entries: [
        { date: "2026-11-01", machine: "workstation", text: "Initialized repository.\nAdded baseline checks." },
        { date: "2026-11-03", machine: null, text: "Completed migration." },
      ],
    });
    expect(logBlocks[1]?.kind).toBe("markdown");

    const mixedRefs = splitWorkstreamBody("## References\n- [[cache-choice]]\n- External note without wikilink");
    expect(mixedRefs[0]?.kind).toBe("references");
    expect(mixedRefs[0]?.referenceSlugs).toBeUndefined();

    // Non-Core slugs (uppercase or leading hyphen) must not be treated as auto-hideable pure references
    const invalidSlugRefs = splitWorkstreamBody("## References\n- [[Cache-Choice]]\n- [[-bad]]");
    expect(invalidSlugRefs[0]?.referenceSlugs).toBeUndefined();
  });

  it("compares semantic versions and shifts date keys", () => {
    expect(isNewerVersion("2.2.0", "2.1.0")).toBe(true);
    expect(isNewerVersion("v2.1.1", "2.1.0")).toBe(true);
    expect(isNewerVersion("2.1.0", "2.1.0")).toBe(false);
    expect(isNewerVersion("2.0.9", "2.1.0")).toBe(false);

    expect(dateKey(new Date(2026, 10, 5))).toBe("2026-11-05");
    expect(shiftDateKey("2026-11-01", -1)).toBe("2026-10-31");
    expect(normalizeDayKey("2026-11-05")).toBe("2026-11-05");
    expect(normalizeDayKey(" 2026-11-05T12:00:00Z ")).toBe(dateKey(new Date("2026-11-05T12:00:00Z")));
    expect(normalizeDayKey("not-a-date")).toBeNull();
    expect(normalizeDayKey(null)).toBeNull();
  });

  it("extracts Markdown h2/h3 headings outside fenced code blocks and strips inline syntax", () => {
    const md = [
      "## Overview",
      "Intro paragraph.",
      "### `setup` & [[deploy-notes|Deploy Guide]]",
      "```md",
      "## Ignored Fenced Heading",
      "```",
      "## **Summary**",
    ].join("\n");

    expect(extractMarkdownHeadings(md)).toEqual([
      { index: 0, line: 1, level: 2, text: "Overview" },
      { index: 1, line: 3, level: 3, text: "setup & Deploy Guide" },
      { index: 2, line: 7, level: 2, text: "Summary" },
    ]);
  });

  it("guards inline math against currency false positives and highlights known code languages", () => {
    expect(isLikelyInlineMath("O(n^2)")).toBe(true);
    expect(isLikelyInlineMath("\\alpha + \\beta")).toBe(true);
    expect(isLikelyInlineMath("10 to ")).toBe(false);
    expect(isLikelyInlineMath(" 10")).toBe(false);
    expect(isLikelyInlineMath("10-")).toBe(false);

    expect(highlightCode("const x = 1;", "ts")).toContain("hljs-keyword");
    expect(highlightCode("plain text", "txt")).toBeNull();
    expect(highlightCode("unknown lang", "no-such-lang")).toBeNull();
  });
});
