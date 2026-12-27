const FENCE_LINE_RE = /^ {0,3}(`{3,}|~{3,})/;

/** Marks which lines belong to fenced code blocks, matching Core's Markdown.CodeFlags rules. */
export function computeCodeFlags(lines: readonly string[]): readonly boolean[] {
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
