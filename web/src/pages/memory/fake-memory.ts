import { vi } from "vitest";
import type { components } from "../../api/schema";

// The service as the memory page's tests see it: fetch stubbed at the network boundary, answering from files each test
// can change, and keeping every request it was sent.

type PageItem = components["schemas"]["PageItem"];
type RawItem = components["schemas"]["RawItem"];
type PageSearchReply = components["schemas"]["PageSearchReply"];
type RawSearchReply = components["schemas"]["RawSearchReply"];

export interface Sent {
  readonly method: string;
  readonly path: string;
  readonly query: URLSearchParams;
  readonly body: unknown;
}

type Answer = { readonly status: number; readonly body: unknown };

interface FakeMemory {
  persona: string | null;
  workstreams: Map<string, string>;
  pages: Map<string, { item: PageItem; text: string }>;
  raw: RawItem[];
  transcripts: Map<string, string[]>;
  pageSearch: (query: string) => PageSearchReply | Answer;
  rawSearch: (query: string) => RawSearchReply | Answer;
  /** Held until released: a request to a path here waits for the test to let it through. */
  readonly held: Map<string, Promise<void>>;
  readonly sent: Sent[];
  sentTo(method: string, path: string): readonly Sent[];
  /** Answers one call its own way, ahead of the usual answer (or leaves it to that, returning nothing), until removed. */
  readonly on: Map<string, (body: unknown, query: URLSearchParams) => Answer | undefined>;
}

const json = (status: number, body: unknown): Answer => ({ status, body });

const PERSONA = `# Persona

## Must
- Never push to main.

## Defaults
- {workstation,claude|omp} Keep output short.
- See [[cache]] first.

## About me
- Builds things at home.

## Capabilities
- rg and jq.

## Domain: network-proxy
Trigger: When editing proxy rules.

### Must
- Check the exit address after every change.
`;

export function page(slug: string, fields: Partial<PageItem> = {}, body = `## Decision\n${slug} body.\n`) {
  const title = fields.title ?? slug;
  const summary = fields.summary ?? `${title} summary.`;
  const updated = fields.updated === undefined ? "2026-12-01" : fields.updated;
  const header = updated
    ? `---\ntitle: ${title}\nsummary: ${summary}\nupdated: ${updated}\n---\n\n`
    : `---\ntitle: ${title}\nsummary: ${summary}\n---\n\n`;
  const text = `${header}${body}`;
  const item: PageItem = {
    slug,
    path: `pages/${slug}.md`,
    title,
    summary,
    updated,
    lines: text.trimEnd().split("\n").length,
    ...fields,
  };
  return { item, text };
}

export function transcript(lines: number): string[] {
  return Array.from({ length: lines }, (_, i) =>
    i % 3 === 2
      ? JSON.stringify({ ts: "2026-11-20T10:00:00Z", role: "tool", summary: `bash: step ${i + 1}` })
      : JSON.stringify({
          ts: "2026-11-20T10:00:00Z",
          role: i % 3 === 0 ? "user" : "assistant",
          text: i === 0 ? "Why is the build failing?" : `line ${i + 1}`,
        }),
  );
}

export function fakeMemory(): FakeMemory {
  const memory: FakeMemory = {
    persona: PERSONA,
    workstreams: new Map([
      [
        "tacit",
        "---\nstatus: active\nsummary: Memory for agents.\n---\n\n## State\nBuilding the memory page.\n\n## Experiments\nTried two layouts.\n\n## Log\n- 2026-12-01 (box): Started.\n- 2026-12-08 (laptop): Settings page done.\n",
      ],
      ["arena", "---\nstatus: paused\n---\n\n## State\nWaiting.\n"],
      ["blog", "---\nstatus: done\nsummary: Moved the blog.\n---\n\n## State\nDone.\n"],
    ]),
    pages: new Map(
      [
        page(
          "cache",
          { title: "Cache uses Valkey", summary: "Moved session cache to Valkey.", updated: "2026-12-08" },
          "## Decision\nUse Valkey, not [[redis]].\n",
        ),
        page("redis", {
          title: "Cache uses Redis",
          summary: "Earlier single-node Redis notes.",
          updated: "2025-01-01",
        }),
        page("crlf", { title: "CRLF breaks hashes", summary: "Normalize to LF in git.", updated: "2026-06-11" }),
        page("pwsh", { title: "Use PowerShell 7", summary: "UTF-8 safe shell on Windows.", updated: "2026-06-12" }),
      ].map((entry) => [entry.item.slug, entry]),
    ),
    raw: [
      {
        id: "box/claude/2026-12/a",
        machine: "box",
        client: "claude",
        started: "2026-12-08T09:00:00",
        ended: "2026-12-08T09:30:00",
        entries: 40,
        title: "Fix the build",
      },
      {
        id: "box/omp/2026-12/b",
        machine: "box",
        client: "omp",
        started: "2026-12-08T15:30:00",
        ended: "2026-12-08T15:45:00",
        entries: 12,
        title: "Add a page",
      },
      {
        id: "laptop/claude/2026-12/c",
        machine: "laptop",
        client: "claude",
        started: "2026-12-02T11:00:00",
        ended: "2026-12-02T11:20:00",
        entries: 8,
        title: null,
      },
      {
        id: "box/claude/2026-11/s1",
        machine: "box",
        client: "claude",
        started: "2026-11-20T10:00:00",
        ended: "2026-11-20T10:40:00",
        entries: 2000,
        title: "Why is the build failing?",
      },
    ],
    transcripts: new Map([["box/claude/2026-11/s1", transcript(2000)]]),
    pageSearch: () => ({ items: [], totalMatches: 0, notes: [], text: "No relevant memory.\n" }),
    rawSearch: () => ({ items: [], totalMatches: 0, notes: [], text: "No relevant memory.\n" }),
    held: new Map(),
    sent: [],
    sentTo: (method, path) => memory.sent.filter((item) => item.method === method && item.path === path),
    on: new Map(),
  };

  const usual = (method: string, url: URL, body: unknown): Answer => {
    const path = decodeURIComponent(url.pathname);
    const query = url.searchParams;
    if (method === "GET" && path === "/api/persona") {
      return memory.persona === null
        ? json(404, { error: "MemoryNotFound", message: "persona.md is missing." })
        : json(200, { text: memory.persona });
    }
    if (method === "GET" && path === "/api/workstreams") {
      return json(200, {
        workstreams: [...memory.workstreams].map(([name, text]) => ({
          name,
          status: /status: (\w+)/.exec(text)?.[1] ?? "active",
          summary: /summary: (.+)/.exec(text)?.[1] ?? "",
        })),
      });
    }
    const ws = /^\/api\/workstreams\/([^/]+)$/.exec(path);
    if (ws?.[1] !== undefined) {
      const text = memory.workstreams.get(ws[1]);
      if (text === undefined) {
        return json(404, { error: "MemoryNotFound", message: `There is no workstream ${ws[1]}.` });
      }
      if (method === "PUT") {
        memory.workstreams.set(ws[1], text.replace(/status: \w+/, `status: ${(body as { status: string }).status}`));
        return json(200, { status: "written", message: "Written." });
      }
      return json(200, { name: ws[1], text, referencedPages: [] });
    }
    if (method === "GET" && path === "/api/pages") {
      return json(200, { pages: [...memory.pages.values()].map((entry) => entry.item) });
    }
    if (method === "POST" && path === "/api/pages/search") {
      const { query: asked } = body as { query: string };
      const reply = memory.pageSearch(asked);
      return "status" in reply ? reply : json(200, reply);
    }
    const pg = /^\/api\/pages\/([^/]+)$/.exec(path);
    if (pg?.[1] !== undefined) {
      const entry = memory.pages.get(pg[1]);
      if (entry === undefined) {
        return json(404, { error: "MemoryNotFound", message: `There is no page ${pg[1]}.` });
      }
      return json(200, { slug: pg[1], text: entry.text });
    }
    if (method === "GET" && path === "/api/raw") {
      const asked = [query.get("machine"), query.get("client"), query.get("month")];
      return json(200, {
        sessions: memory.raw.filter((session) =>
          session.id
            .split("/")
            .slice(0, 3)
            .every((part, i) => asked[i] === null || asked[i] === part),
        ),
      });
    }
    if (method === "POST" && path === "/api/raw/search") {
      const { query: asked } = body as { query: string };
      const reply = memory.rawSearch(asked);
      return "status" in reply ? reply : json(200, reply);
    }
    if (method === "GET" && path === "/api/raw/lines") {
      const id = query.get("id") ?? "";
      const lines = memory.transcripts.get(id);
      if (lines === undefined) {
        return json(404, { error: "MemoryNotFound", message: `There is no transcript ${id}.` });
      }
      const from = Number(query.get("from") ?? 1);
      const shown = lines.slice(from - 1, from - 1 + Number(query.get("limit") ?? 50));
      return json(200, { id, from, to: from + shown.length - 1, total: lines.length, lines: shown });
    }
    return json(404, { error: "RequestInvalid", message: `No fake for ${method} ${path}.` });
  };

  vi.stubGlobal("fetch", async (request: Request) => {
    const url = new URL(request.url);
    const text = await request.text();
    const body: unknown = text === "" ? null : JSON.parse(text);
    memory.sent.push({ method: request.method, path: decodeURIComponent(url.pathname), query: url.searchParams, body });
    await memory.held.get(url.pathname);
    const key = `${request.method} ${decodeURIComponent(url.pathname)}`;
    const answer = memory.on.get(key)?.(body, url.searchParams) ?? usual(request.method, url, body);
    return new Response(JSON.stringify(answer.body), {
      status: answer.status,
      headers: { "Content-Type": "application/json" },
    });
  });
  return memory;
}
