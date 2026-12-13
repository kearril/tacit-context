import { describe, expect, it } from "vitest";
import { dateKey, isNewerVersion, rewriteWikilinks, shiftDateKey, splitPersona, stripFrontMatter } from "./format";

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
    expect(parsed.global).toContain("Be concise.");
    expect(parsed.domains).toHaveLength(2);
    expect(parsed.domains[0]?.name).toBe("network-proxy");
    expect(parsed.domains[0]?.trigger).toBe("When configuring proxy routes");
    expect(parsed.domains[1]?.name).toBe("frontend-design");
    expect(parsed.domains[1]?.markdown).toContain("Avoid nested cards.");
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
      "Keep `[[inline-ignored]]` intact.",
      "```md",
      "[[fenced-ignored]]",
      "```",
    ].join("\n");

    const out = rewriteWikilinks(md);
    expect(out).toContain("[cache-choice](tacit-page://cache-choice)");
    expect(out).toContain("[DB Pool](tacit-page://db-pool)");
    expect(out).toContain("`[[inline-ignored]]`");
    expect(out).toContain("[[fenced-ignored]]");
  });

  it("compares semantic versions and shifts date keys", () => {
    expect(isNewerVersion("2.2.0", "2.1.0")).toBe(true);
    expect(isNewerVersion("v2.1.1", "2.1.0")).toBe(true);
    expect(isNewerVersion("2.1.0", "2.1.0")).toBe(false);
    expect(isNewerVersion("2.0.9", "2.1.0")).toBe(false);

    expect(dateKey(new Date(2026, 10, 5))).toBe("2026-11-05");
    expect(shiftDateKey("2026-11-01", -1)).toBe("2026-10-31");
  });
});
