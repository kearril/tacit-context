export const EMPTY_TURNS: readonly ParsedTurn[] = [];
const PARSED_PAGE_CACHE = new WeakMap<readonly string[], readonly ParsedTurn[]>();

export interface ParsedTurn {
  readonly lineNumber: number;
  readonly role: string;
  readonly ts?: string;
  readonly text?: string;
  readonly summary?: string;
  readonly title?: string;
  readonly cwd?: string;
  readonly rawLine: string;
}

export type TranscriptEntry =
  | { readonly kind: "turn"; readonly id: number; readonly turn: ParsedTurn }
  | { readonly kind: "tools"; readonly id: number; readonly turns: readonly ParsedTurn[] };

function parseJsonlLine(line: string, lineNumber: number): ParsedTurn {
  try {
    const parsed: unknown = JSON.parse(line);
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
      return { lineNumber, role: "raw", text: line, rawLine: line };
    }
    const obj = parsed as Record<string, unknown>;
    return {
      lineNumber,
      role: typeof obj.role === "string" ? obj.role : "unknown",
      ts: typeof obj.ts === "string" ? obj.ts : undefined,
      text: typeof obj.text === "string" ? obj.text : undefined,
      summary: typeof obj.summary === "string" ? obj.summary : undefined,
      title: typeof obj.title === "string" ? obj.title : undefined,
      cwd: typeof obj.cwd === "string" ? obj.cwd : undefined,
      rawLine: line,
    };
  } catch {
    return { lineNumber, role: "raw", text: line, rawLine: line };
  }
}

export function parsePageLines(lines: readonly string[], fromLine: number): readonly ParsedTurn[] {
  const cached = PARSED_PAGE_CACHE.get(lines);
  if (cached) return cached;
  const parsed = lines.map((line, idx) => parseJsonlLine(line, fromLine + idx)).filter((turn) => turn.role !== "meta");
  PARSED_PAGE_CACHE.set(lines, parsed);
  return parsed;
}

export function groupTranscriptTurns(turns: readonly ParsedTurn[]): readonly TranscriptEntry[] {
  const entries: TranscriptEntry[] = [];
  let i = 0;
  while (i < turns.length) {
    const current = turns[i];
    if (current.role === "tool") {
      const start = i;
      const group: ParsedTurn[] = [];
      while (i < turns.length && turns[i].role === "tool") {
        group.push(turns[i]);
        i += 1;
      }
      entries.push({ kind: "tools", id: start, turns: group });
    } else {
      entries.push({ kind: "turn", id: i, turn: current });
      i += 1;
    }
  }
  return entries;
}

export function summarizePromptText(text: string | undefined): string {
  if (!text) {
    return "";
  }
  const firstLine = text
    .split("\n")
    .map((line) => line.trim())
    .find((line) => line.length > 0);
  return firstLine ?? text.trim();
}
