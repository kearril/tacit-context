import { describe, expect, it } from "vitest";
import { markedWords, pageBody, parsePersona, parseTranscriptLine, parseWorkstream, plainExcerpt } from "./memory";

describe("pageBody", () => {
  it("leaves the header out of the body", () => {
    expect(pageBody("---\ntitle: Cache\nsummary: Valkey cache\n---\n\n## Decision\nValkey.\n")).toBe(
      "\n## Decision\nValkey.\n",
    );
  });

  it("takes a file without a header as all body", () => {
    expect(pageBody("## Decision\nValkey.\n")).toBe("## Decision\nValkey.\n");
  });
});

describe("parsePersona", () => {
  const persona = `# Persona

## Defaults
- {workstation,claude|omp} Keep output short.

## Must
- Never push to main.

## Notes
- Something of my own.

## Domain: network-proxy
Trigger: When editing proxy rules.

### Must
- {home-server} Never expose loopback proxies.

## Domain: empty
`;

  it("puts the four standing parts first in their usual order, then the file's own", () => {
    expect(parsePersona(persona).parts.map((part) => part.name)).toEqual(["Must", "Defaults", "Notes"]);
  });

  it("splits a rule's scope into AND clauses of OR choices", () => {
    const defaults = parsePersona(persona).parts.find((part) => part.name === "Defaults");
    expect(defaults?.rules).toEqual([{ scope: [["workstation"], ["claude", "omp"]], text: "Keep output short." }]);
  });

  it("reads each domain with its trigger and its parts", () => {
    expect(parsePersona(persona).domains).toEqual([
      {
        name: "network-proxy",
        trigger: "When editing proxy rules.",
        parts: [{ name: "Must", rules: [{ scope: [["home-server"]], text: "Never expose loopback proxies." }] }],
      },
      { name: "empty", trigger: null, parts: [] },
    ]);
  });

  it("keeps a rule's indented lines with it, and does not split at a heading inside fenced code", () => {
    const rules = parsePersona("## Defaults\n- one\n  more of one\n- two\n  ```md\n  ## not a heading\n  ```\n")
      .parts[0]?.rules;
    expect(rules?.map((rule) => rule.text)).toEqual(["one\nmore of one", "two\n```md\n## not a heading\n```"]);
  });

  it("does not take braces that are not a scope prefix for one", () => {
    const rules = parsePersona('## Defaults\n- {"a": 1} is JSON.\n').parts[0]?.rules;
    expect(rules).toEqual([{ scope: null, text: '{"a": 1} is JSON.' }]);
  });
});

describe("parseWorkstream", () => {
  it("reads its header, and its log with date and machine from tacit's own lines, newest first, other lines whole", () => {
    const ws = parseWorkstream(
      '---\nstatus: active\nsummary: "Ship v2"\n---\n\n## Log\n- 2026-12-01 (box): Started.\n- 2026-12-02 (laptop): Went on.\n- Wrote by hand.\n',
    );
    expect(ws.status).toBe("active");
    expect(ws.summary).toBe("Ship v2");
    expect(ws.log).toEqual([
      { date: null, machine: null, text: "Wrote by hand." },
      { date: "2026-12-02", machine: "laptop", text: "Went on." },
      { date: "2026-12-01", machine: "box", text: "Started." },
    ]);
  });

  it("separates the log from the other sections", () => {
    const ws = parseWorkstream(
      "---\nstatus: paused\n---\n\n## State\nWaiting.\n\n## Experiments\nNone yet.\n\n## Log\n- 2026-12-01 (box): Paused.\n",
    );
    expect(ws.status).toBe("paused");
    expect(ws.summary).toBeNull();
    expect(ws.sections.map((section) => section.heading)).toEqual(["State", "Experiments"]);
    expect(ws.log).toHaveLength(1);
  });
});

describe("parseTranscriptLine", () => {
  it("reads turns and tool calls, and nothing from a line it cannot read", () => {
    expect(parseTranscriptLine('{"ts":"2026-12-01T08:00:00Z","role":"user","text":"Hi"}', 3)).toEqual({
      line: 3,
      role: "user",
      at: "2026-12-01T08:00:00Z",
      text: "Hi",
    });
    expect(parseTranscriptLine('{"role":"tool","summary":"bash: ls"}', 4)).toEqual({
      line: 4,
      role: "tool",
      at: null,
      summary: "bash: ls",
    });
    expect(parseTranscriptLine("not json", 5)).toBeNull();
    expect(parseTranscriptLine('{"role":"system","text":"x"}', 6)).toBeNull();
  });
});

describe("plainExcerpt", () => {
  it("drops markdown marks and headings, and names links by their label", () => {
    expect(
      plainExcerpt(
        "## Decision\n- Use `Valkey`, see [[cache-old|the old page]].\n\n| a | b |\n| --- | --- |\n| 1 | 2 |",
      ),
    ).toBe("Use Valkey, see the old page. a · b 1 · 2");
  });
});

describe("markedWords", () => {
  it("marks a Chinese phrase whole and by each pair of characters, longest first", () => {
    expect(markedWords("检索精排 bge")).toEqual(["检索精排", "bge", "检索", "索精", "精排"]);
  });
});
