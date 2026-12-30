// @vitest-environment jsdom
import "../test-dom-setup";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "bun:test";
import type { components } from "@/api/schema";
import { routes } from "@/app/router";
import { dateKey, formatClock, shiftDateKey } from "@/lib/format";
import { resetThemeForTest } from "@/lib/theme";

type TacitStatus = components["schemas"]["TacitStatus"];
type SettingsDocument = components["schemas"]["SettingsDocument"];

interface MockBackend {
  status: TacitStatus;
  settings: SettingsDocument;
  personaText: string;
  workstreams: components["schemas"]["WorkstreamItem"][];
  workstreamDocs: Record<string, components["schemas"]["WorkstreamDocument"]>;
  pages: components["schemas"]["PageItem"][];
  pageDocs: Record<string, components["schemas"]["PageDocument"]>;
  rawSessions: components["schemas"]["RawItem"][];
  rawLines: Record<string, string[]>;
  logDays: Record<string, components["schemas"]["ServiceLogDay"]>;
  conflictOnce: boolean;
  markersBrokenOnce: boolean;
  updateLatest: string;
  lastPutWorkstream: { name: string; status: string } | null;
  workstreamGetHold: { name: string; promise: Promise<void> } | null;
  lastClearRawBody: { id?: string | null; client?: string | null } | null;
  clearRawCalled: number;
  scanReply: components["schemas"]["TranscriptScan"];
  logsGetCount: number;
}

function setting<T>(value: T, def: T = value, source: "default" | "file" = "default", editable = true) {
  return { value, default: def, source, editable };
}

function createMockBackend(): MockBackend {
  const today = dateKey(new Date());
  const yesterday = shiftDateKey(today, -1);
  return {
    status: {
      version: "2.1.0",
      generation: 1,
      pid: 1234,
      managed: false,
      machine: "workstation",
      description: "Primary dev box",
      listener: "0.0.0.0:18888",
      restartNeeded: false,
      restartProblem: null,
      embedding: { url: "http://127.0.0.1:8000/v1", model: "bge-m3", key: null },
      decision: { url: "http://127.0.0.1:8001/v1", model: "jev-latest", key: "configFile" },
      transcripts: 12,
      scanMinutes: 15,
      context: {
        pages: 7,
        activeWorkstreams: 2,
        totalWorkstreams: 3,
        totalTranscripts: 12,
        embeddedChunks: 45,
        totalChunks: 50,
      },
      repos: [
        { repo: "context", path: "/home/dev/.tacit/context", state: "synced", ahead: 0, message: null },
        { repo: "raw", path: "/home/dev/.tacit/raw", state: "local", ahead: 0, message: null },
      ],
      clients: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          injected: true,
          captured: true,
          capture: {
            lastRunAt: "2026-11-12T09:50:00.000Z",
            lastOkAt: "2026-11-12T09:50:00.000Z",
            lastCapturedAt: "2026-11-12T09:30:00.000Z",
            lastError: null,
          },
        },
      ],
      files: {
        home: "/home/dev/.tacit",
        config: "/home/dev/.tacit/config.yaml",
        logs: "/home/dev/.tacit/logs",
      },
    },
    settings: {
      hash: "hash-1",
      restartNeeded: false,
      machineName: setting("workstation", "workstation", "file", false),
      description: setting("Primary dev box", null as string | null, "file"),
      port: setting(18888, 18888, "default", false),
      allowedHosts: setting(["dev-box.local"], [] as string[], "file"),
      contextPath: setting("/home/dev/.tacit/context", "/home/dev/.tacit/context", "default", false),
      rawPath: setting("/home/dev/.tacit/raw", "/home/dev/.tacit/raw", "default", false),
      pullMinutes: setting(5, 5),
      scanMinutes: setting(15, 15),
      idleMinutes: setting(5, 5),
      topK: setting(5, 5),
      abstainThreshold: setting(0.85, 0.85),
      embedding: {
        url: "http://127.0.0.1:8000/v1",
        model: "bge-m3",
        provider: "generic",
        apiKey: { source: null, variable: "TACIT_EMBEDDING_API_KEY" },
      },
      decision: {
        url: "http://127.0.0.1:8001/v1",
        model: "jev-latest",
        provider: "generic",
        apiKey: { source: "configFile", variable: "TACIT_DECISION_API_KEY" },
      },
      clients: setting(
        [
          {
            name: "claude",
            contextFile: "~/.claude/CLAUDE.md",
            capture: ["python3", "/opt/plugins/claude.py"],
          },
        ],
        [],
        "file",
      ),
      presets: [
        { name: "claude", label: "Claude Code", contextFile: "~/.claude/CLAUDE.md" },
        { name: "codex", label: "Codex", contextFile: "~/.codex/AGENTS.md" },
      ],
    },
    personaText: [
      "## Must",
      "- Reply in concise Chinese.",
      "- {claude} Prefer tool hooks in Claude sessions.",
      "- {dev-box} Check local build cache first.",
      "- {workstation} Use desktop preview window.",
      "",
      "## Domain: network-proxy",
      "Trigger: When configuring local proxies",
      "### Defaults",
      "- Verify TLS before switching traffic.",
    ].join("\n"),
    workstreams: [
      { name: "my-app", status: "active", summary: "Ship clean web UI" },
      { name: "db-migration", status: "paused", summary: "Hold until weekend window" },
    ],
    workstreamDocs: {
      "my-app": {
        name: "my-app",
        status: "active",
        summary: "Ship clean web UI",
        text: [
          "---",
          "status: active",
          "summary: Ship clean web UI",
          "---",
          "",
          "## State",
          "Building [[cache-choice]].",
          "",
          "## Log",
          "- 2026-11-05 (workstation): Shipped layout base.",
          "",
          "## References",
          "- [[cache-choice]]",
        ].join("\n"),
        referencedPages: [
          {
            slug: "cache-choice",
            path: "pages/cache-choice.md",
            title: "Cache Choice",
            summary: "Use SQLite for local derived index",
          },
        ],
      },
      "db-migration": {
        name: "db-migration",
        status: "paused",
        summary: "Hold until weekend window",
        text: "---\nstatus: paused\nsummary: Hold until weekend window\n---\n\n## State\nWaiting.\n",
        referencedPages: [],
      },
    },
    pages: [
      {
        slug: "cache-choice",
        title: "Cache Choice",
        summary: "Use SQLite for local derived index",
        updated: "2026-11-05",
        lines: 28,
        path: "pages/cache-choice.md",
        workstreams: [
          { name: "my-app", status: "active", summary: "Ship clean web UI" },
          { name: "db-migration", status: "paused", summary: "Migrate database schema" },
        ],
      },
      {
        slug: "deploy-notes",
        title: "Deploy Notes",
        summary: "Release archive packaging checklist",
        updated: "2026-11-02",
        lines: 42,
        path: "pages/deploy-notes.md",
        workstreams: [],
      },
    ],
    pageDocs: {
      "cache-choice": {
        slug: "cache-choice",
        title: "Cache Choice",
        summary: "Use SQLite for local derived index",
        updated: "2026-11-05",
        text: "---\ntitle: Cache Choice\nsummary: Use SQLite for local derived index\nupdated: 2026-11-05\n---\n\nSee [[deploy-notes|Deploy Guide]] for packaging.\n",
        links: [{ slug: "deploy-notes", title: "Deploy Notes", summary: "Release archive packaging checklist" }],
        referencedBy: {
          workstreams: [{ name: "my-app", status: "active", summary: "Ship clean web UI" }],
          pages: [],
        },
      },
      "deploy-notes": {
        slug: "deploy-notes",
        title: "Deploy Notes",
        summary: "Release archive packaging checklist",
        updated: "2026-11-02",
        text: "---\ntitle: Deploy Notes\nsummary: Release archive packaging checklist\nupdated: 2026-11-02\n---\n\nRun smoke checks before tagging.\n",
        links: [],
        referencedBy: {
          workstreams: [],
          pages: [{ slug: "cache-choice", title: "Cache Choice", summary: "Use SQLite for local derived index" }],
        },
      },
    },
    rawSessions: [
      {
        id: "workstation/claude/2026-11/s1",
        machine: "workstation",
        client: "claude",
        started: `${today}T09:00:00Z`,
        ended: `${today}T09:30:00Z`,
        entries: 100,
        title: "Build new web interface",
        cwd: "~/projects/my-app",
        project: "my-app",
      },
      {
        id: "dev-box/codex/2026-11/s2",
        machine: "dev-box",
        client: "codex",
        started: `${yesterday}T14:00:00Z`,
        ended: `${yesterday}T14:20:00Z`,
        entries: 2,
        title: "Debug proxy timeouts",
        cwd: "~/infra",
        project: "infra",
      },
    ],
    rawLines: {
      "workstation/claude/2026-11/s1": Array.from({ length: 100 }, (_, i) =>
        JSON.stringify({
          ts: `${today}T09:00:00Z`,
          role: i % 2 === 0 ? "user" : "assistant",
          text: `Turn number ${i + 1}`,
        }),
      ),
      "dev-box/codex/2026-11/s2": [
        JSON.stringify({ ts: `${yesterday}T14:00:00Z`, role: "user", text: "Check proxy logs" }),
        JSON.stringify({ ts: `${yesterday}T14:01:00Z`, role: "tool", summary: "bash: tail -n 20 proxy.log" }),
        JSON.stringify({ ts: `${yesterday}T14:01:12Z`, role: "tool", summary: "read: config/proxy.yaml" }),
      ],
    },
    logDays: {
      [today]: {
        date: today,
        today,
        next: 0,
        entries: [
          { time: `${today}T08:15:00Z`, level: "warning", message: "Slow sync on /tmp/context" },
          { time: `${today}T08:20:00Z`, level: "error", message: "Probe timeout reaching model" },
        ],
      },
    },
    conflictOnce: false,
    markersBrokenOnce: false,
    updateLatest: "2.2.0",
    lastPutWorkstream: null,
    workstreamGetHold: null,
    lastClearRawBody: null,
    clearRawCalled: 0,
    scanReply: {
      added: 1,
      updated: 0,
      waiting: 0,
      skipped: 0,
      redactions: 0,
      clients: [{ client: "claude", added: 1, updated: 0, skipped: 0, waiting: 0, redactions: 0, error: null }],
    },
    logsGetCount: 0,
  };
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });
}

function installFetchMock(backend: MockBackend) {
  const handler = async (input: URL | RequestInfo, init?: RequestInit) => {
    const rawUrl = typeof input === "string" ? input : input instanceof URL ? input.toString() : input.url;
    const url = new URL(rawUrl, "http://localhost");
    const method = (init?.method ?? (input instanceof Request ? input.method : "GET")).toUpperCase();
    const pathname = url.pathname;
    const headers = new Headers(init?.headers ?? (input instanceof Request ? input.headers : undefined));
    if (
      (method === "POST" || method === "PUT") &&
      headers.get("content-type")?.split(";")[0]?.trim().toLowerCase() !== "application/json"
    ) {
      return jsonResponse({ error: "ApiContentTypeRefused", message: "Writes must send application/json." }, 415);
    }

    if (method === "GET" && pathname === "/api/status") {
      return jsonResponse(backend.status);
    }
    if (method === "GET" && pathname === "/api/update-check") {
      return jsonResponse({
        latestVersion: backend.updateLatest,
        releaseUrl: `https://github.com/kearril/tacit-context/releases/tag/v${backend.updateLatest}`,
      });
    }
    if (method === "GET" && pathname === "/api/persona") {
      return jsonResponse({ text: backend.personaText });
    }
    if (method === "GET" && pathname === "/api/workstreams") {
      return jsonResponse({ workstreams: backend.workstreams });
    }
    if (method === "GET" && pathname.startsWith("/api/workstreams/")) {
      const name = decodeURIComponent(pathname.slice("/api/workstreams/".length));
      if (backend.workstreamGetHold?.name === name) {
        await backend.workstreamGetHold.promise;
      }
      const doc = backend.workstreamDocs[name];
      return doc ? jsonResponse(doc) : jsonResponse({ error: "not_found", message: "missing" }, 404);
    }
    if (method === "PUT" && pathname.startsWith("/api/workstreams/") && pathname.endsWith("/status")) {
      const name = decodeURIComponent(pathname.slice("/api/workstreams/".length, -"/status".length));
      const rawBody =
        typeof init?.body === "string" ? init.body : input instanceof Request ? await input.clone().text() : "{}";
      const parsed = JSON.parse(rawBody) as { status?: string };
      let updatedItem = backend.workstreams.find((w) => w.name === name);
      if (parsed.status) {
        backend.lastPutWorkstream = { name, status: parsed.status };
        backend.workstreams = backend.workstreams.map((w) => (w.name === name ? { ...w, status: parsed.status! } : w));
        updatedItem = backend.workstreams.find((w) => w.name === name);
        if (backend.workstreamDocs[name]) {
          backend.workstreamDocs[name] = {
            ...backend.workstreamDocs[name],
            status: parsed.status,
            text: backend.workstreamDocs[name].text.replace(/status:\s*\w+/, `status: ${parsed.status}`),
          };
        }
      }
      return updatedItem
        ? jsonResponse(updatedItem)
        : jsonResponse({ error: "ContextNotFound", message: `There is no workstream ${name}.` }, 404);
    }
    if (method === "GET" && pathname === "/api/pages") {
      return jsonResponse({ pages: backend.pages });
    }
    if (method === "GET" && pathname.startsWith("/api/pages/")) {
      const slug = decodeURIComponent(pathname.slice("/api/pages/".length));
      const doc = backend.pageDocs[slug];
      return doc ? jsonResponse(doc) : jsonResponse({ error: "not_found", message: "missing" }, 404);
    }
    if (method === "GET" && pathname === "/api/raw") {
      return jsonResponse({ sessions: backend.rawSessions, total: backend.rawSessions.length });
    }
    if (method === "GET" && pathname === "/api/raw/outline") {
      const id = url.searchParams.get("id") ?? "";
      if (id === "invalid-id") {
        return jsonResponse({ error: "requestInvalid", message: `"${id}" is not a valid transcript id.` }, 400);
      }
      const all = backend.rawLines[id];
      if (!all) {
        return jsonResponse({ error: "not_found", message: `There is no transcript ${id}.` }, 404);
      }
      const turns: components["schemas"]["RawOutlineTurn"][] = [];
      for (let i = 0; i < all.length; i++) {
        try {
          const obj = JSON.parse(all[i]) as { role?: string; text?: string; ts?: string };
          if (obj && obj.role === "user") {
            turns.push({
              turn: turns.length + 1,
              lineFrom: i + 1,
              lineTo: i + 1,
              timestamp: obj.ts ?? null,
              userPreview: obj.text?.split("\n")[0] ?? null,
              assistantPreview: null,
              assistantChars: 0,
              toolCount: 0,
            });
          }
        } catch {
          // ignore malformed lines
        }
      }
      return jsonResponse({
        id,
        totalLines: all.length,
        totalTurns: turns.length,
        title: backend.rawSessions.find((s) => s.id === id)?.title ?? id,
        cwd: backend.rawSessions.find((s) => s.id === id)?.cwd ?? null,
        turns,
      });
    }
    if (method === "GET" && pathname === "/api/raw/lines") {
      const id = url.searchParams.get("id") ?? "";
      if (id === "invalid-id") {
        return jsonResponse({ error: "requestInvalid", message: `"${id}" is not a valid transcript id.` }, 400);
      }
      const from = Number.parseInt(url.searchParams.get("from") ?? "1", 10);
      const limit = Number.parseInt(url.searchParams.get("limit") ?? "80", 10);
      const all = backend.rawLines[id];
      if (!all) {
        return jsonResponse({ error: "not_found", message: `There is no transcript ${id}.` }, 404);
      }
      const slice = all.slice(from - 1, from - 1 + limit);
      return jsonResponse({
        id,
        title: backend.rawSessions.find((s) => s.id === id)?.title ?? id,
        cwd: backend.rawSessions.find((s) => s.id === id)?.cwd ?? null,
        from,
        to: from - 1 + slice.length,
        total: all.length,
        lines: slice,
      });
    }
    if (method === "POST" && pathname === "/api/raw/scan") {
      return jsonResponse(backend.scanReply);
    }
    if (method === "POST" && pathname === "/api/raw/clear") {
      backend.clearRawCalled += 1;
      const rawBody =
        typeof init?.body === "string" ? init.body : input instanceof Request ? await input.clone().text() : "{}";
      const body = JSON.parse(rawBody || "{}") as { id?: string | null; client?: string | null };
      backend.lastClearRawBody = body;
      if (body.id) {
        backend.rawSessions = backend.rawSessions.filter((s) => s.id !== body.id);
        delete backend.rawLines[body.id];
        return jsonResponse({ removed: 1, scope: "session" });
      }
      return jsonResponse({ removed: 12, scope: "local" });
    }
    if (method === "POST" && pathname === "/api/reindex") {
      return jsonResponse({ transcripts: 12 });
    }
    if (method === "POST" && pathname === "/api/sync") {
      return jsonResponse({ repos: backend.status.repos });
    }
    if (method === "GET" && pathname === "/api/logs") {
      backend.logsGetCount += 1;
      const dates = Object.keys(backend.logDays).sort().reverse();
      return jsonResponse({ today: dateKey(new Date()), dates });
    }
    if (method === "GET" && pathname.startsWith("/api/logs/")) {
      const date = pathname.slice("/api/logs/".length);
      const day = backend.logDays[date];
      return jsonResponse(day ?? { date, today: dateKey(new Date()), entries: [], next: 0 });
    }
    if (method === "GET" && pathname === "/api/settings") {
      return jsonResponse(backend.settings);
    }
    if (method === "PUT" && pathname === "/api/settings") {
      if (backend.markersBrokenOnce) {
        backend.markersBrokenOnce = false;
        return jsonResponse({ error: "MarkersBroken", message: "Managed block markers are damaged" }, 409);
      }
      if (backend.conflictOnce) {
        backend.conflictOnce = false;
        backend.settings = {
          ...backend.settings,
          hash: "hash-2",
          topK: setting(9, 5, "file"),
        };
        return jsonResponse({ error: "ConfigChanged", message: "Changed elsewhere" }, 409);
      }
      backend.settings = {
        ...backend.settings,
        hash: "hash-saved",
        restartNeeded: true,
      };
      backend.status = { ...backend.status, restartNeeded: true };
      return jsonResponse({ hash: "hash-saved", restartNeeded: true });
    }
    if (method === "POST" && pathname === "/api/probe") {
      return jsonResponse({
        results: [
          {
            role: "embedding",
            model: "bge-m3",
            outcome: "succeeded",
            failure: null,
            statusCode: 200,
            responseBody: null,
            elapsedMilliseconds: 42,
          },
        ],
      });
    }
    if (method === "POST" && pathname === "/api/restart") {
      backend.status = {
        ...backend.status,
        generation: backend.status.generation + 1,
        restartNeeded: false,
      };
      backend.settings = { ...backend.settings, restartNeeded: false };
      return jsonResponse({ restarted: true });
    }
    return jsonResponse({ error: "not_found", message: `Unhandled ${method} ${pathname}` }, 404);
  };
  return vi
    .spyOn(globalThis, "fetch")
    .mockImplementation(Object.assign(handler, { preconnect: globalThis.fetch.preconnect }));
}

function renderAt(initialPath: string) {
  const qc = new QueryClient({
    defaultOptions: {
      queries: { retry: false, gcTime: 0 },
      mutations: { retry: false },
    },
  });
  const router = createMemoryRouter(routes, { initialEntries: [initialPath] });
  const view = render(
    <QueryClientProvider client={qc}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return { ...view, router };
}

describe("TacitContext Web UI", () => {
  let backend: MockBackend;
  let fetchSpy: ReturnType<typeof installFetchMock>;

  beforeEach(() => {
    window.localStorage.clear();
    document.documentElement.classList.remove("dark");
    const existingMeta = document.querySelector('meta[name="color-scheme"]');
    if (!existingMeta) {
      const meta = document.createElement("meta");
      meta.name = "color-scheme";
      meta.content = "light dark";
      document.head.appendChild(meta);
    }
    resetThemeForTest();
    backend = createMockBackend();
    fetchSpy = installFetchMock(backend);
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it("renders overview dashboard, heatmap, charts, device status, and quick sync", async () => {
    const user = userEvent.setup();
    renderAt("/");

    expect(await screen.findByText("workstation")).toBeTruthy();

    // Device panel renders vector coverage ring and today warning notice bar; top bar hosts version pill
    const devicePanel = screen.getByLabelText("概览");
    expect(within(devicePanel).getByText("45 / 50 块")).toBeTruthy();
    expect(await within(screen.getByRole("banner")).findByText("v2.1.0")).toBeTruthy();
    await user.click(within(screen.getByRole("banner")).getByRole("button", { name: "v2.1.0 · 点击检查更新" }));
    expect(await screen.findByText("发现新版本 2.2.0")).toBeTruthy();
    expect(await within(devicePanel).findByText("今日有 2 条服务日志告警")).toBeTruthy();

    // Connected clients section renders standalone client grid card
    const clientsSection = screen.getByLabelText("已接入客户端");
    expect(within(clientsSection).getByText("Claude Code")).toBeTruthy();
    expect(within(clientsSection).getByText("已注入 · 采集中")).toBeTruthy();

    // Activity heatmap renders all-activity grid and opens a floating popover on day click
    const heatmap = screen.getByLabelText("近半年记忆活跃热力图");
    expect(within(heatmap).getByText("记忆活跃度")).toBeTruthy();
    const today = dateKey(new Date());
    await user.click(within(heatmap).getByRole("button", { name: new RegExp(`^${today}`) }));
    const dayPopover = await screen.findByRole("dialog");
    expect(within(dayPopover).getByText("Build new web interface")).toBeTruthy();
    await user.click(within(dayPopover).getByRole("button", { name: "关闭" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    // Growth & breakdown chart panels render and switch tabs
    const trend = screen.getByLabelText("个人上下文累计增长曲线");
    expect(within(trend).getByText("记忆积累")).toBeTruthy();
    await user.click(within(trend).getByRole("tab", { name: "Pages" }));
    const breakdown = screen.getByLabelText("Raw 会话项目与来源分布图");
    expect(within(breakdown).getByText("会话分布")).toBeTruthy();
    await user.click(within(breakdown).getByRole("tab", { name: "客户端" }));
    await user.click(within(breakdown).getByRole("tab", { name: "设备" }));

    // Quick actions group inside DeviceStatusCard triggers immediate sync cleanly
    const actionsGroup = within(devicePanel).getByRole("group", { name: "服务快捷操作" });
    await user.click(within(actionsGroup).getByRole("button", { name: "立即同步" }));
    await waitFor(() =>
      expect(
        fetchSpy.mock.calls.some(([input, init]) => {
          const rawUrl = typeof input === "string" ? input : input instanceof URL ? input.toString() : input.url;
          const method = (init?.method ?? (input instanceof Request ? input.method : "GET")).toUpperCase();
          return method === "POST" && new URL(rawUrl, "http://localhost").pathname === "/api/sync";
        }),
      ).toBe(true),
    );
  });

  it("restarts service cleanly from Overview quick action toolbar when restart is needed", async () => {
    const user = userEvent.setup();
    backend.status = { ...backend.status, restartNeeded: true };
    renderAt("/");

    const actionsGroup = await screen.findByRole("group", { name: "服务快捷操作" });
    await user.click(within(actionsGroup).getByRole("button", { name: "重启服务" }));
    await waitFor(() => expect(backend.status.generation).toBe(2));
  });

  it("navigates persona global and domain views and filters by client/machine toggles", async () => {
    const user = userEvent.setup();
    renderAt("/persona");

    expect(await screen.findByText("Reply in concise Chinese.")).toBeTruthy();
    expect(screen.getByText("Prefer tool hooks in Claude sessions.")).toBeTruthy();
    expect(screen.getByText("Check local build cache first.")).toBeTruthy();
    expect(screen.getByText("Use desktop preview window.")).toBeTruthy();

    // Multi-select filter toggle by machine keeps untagged + matching rules and hides non-matching machine rules
    const machineGroup = screen.getByRole("group", { name: "机器" });
    await user.click(within(machineGroup).getByRole("button", { name: "dev-box" }));
    expect(screen.getByText("Check local build cache first.")).toBeTruthy();
    expect(screen.queryByText("Use desktop preview window.")).toBeNull();

    await user.click(screen.getByRole("button", { name: /network-proxy/ }));
    expect(await screen.findByText("Verify TLS before switching traffic.")).toBeTruthy();
    expect(screen.getByText("Trigger: When configuring local proxies")).toBeTruthy();
  });

  it("filters workstreams by multi-select status pills, hides duplicate References, switches status via segmented control, and follows referenced page links", async () => {
    const user = userEvent.setup();
    renderAt("/workstreams");

    expect(await screen.findByText(/Building/)).toBeTruthy();
    expect(screen.getByText("2026-11-05")).toBeTruthy();
    expect(screen.getByText("workstation")).toBeTruthy();
    // Pure wikilink ## References section is hidden because header chips already list referencedPages
    expect(screen.queryByRole("heading", { name: "References" })).toBeNull();

    // Multi-select status filter pills
    const filterGroup = screen.getByRole("group", { name: "状态" });
    await user.click(within(filterGroup).getByRole("button", { name: /Active/ }));
    expect(screen.getByRole("link", { name: /my-app/ })).toBeTruthy();
    expect(screen.queryByRole("link", { name: /db-migration/ })).toBeNull();

    // Changing status under an active filter without URL :name pins the detail view instead of jumping away
    const statusSwitch = screen.getByRole("radiogroup", { name: "状态" });
    const activeRadio = within(statusSwitch).getByRole("radio", { name: "Active" });
    const pausedRadio = within(statusSwitch).getByRole("radio", { name: "Paused" });
    expect(activeRadio.tabIndex).toBe(0);
    expect(pausedRadio.tabIndex).toBe(-1);

    // Keyboard ArrowRight moves focus and updates status
    activeRadio.focus();
    await user.keyboard("{ArrowRight}");
    await waitFor(() => expect(backend.lastPutWorkstream).toEqual({ name: "my-app", status: "paused" }));
    expect(screen.getByRole("heading", { name: "my-app" })).toBeTruthy();

    await user.click(within(statusSwitch).getByRole("radio", { name: "Done" }));
    await waitFor(() => expect(backend.lastPutWorkstream).toEqual({ name: "my-app", status: "done" }));

    // Clear filter and verify db-migration is selectable
    await user.click(screen.getAllByRole("button", { name: "清空" })[0]);
    expect(screen.getByRole("link", { name: /db-migration/ })).toBeTruthy();

    // Referenced page pill navigates directly into Pages view
    await user.click(await screen.findByRole("link", { name: /Cache Choice/ }));
    expect(await screen.findByRole("heading", { name: "Cache Choice" })).toBeTruthy();
  });

  it("blocks workstream status writes while the next detail is still loading", async () => {
    const user = userEvent.setup();
    renderAt("/workstreams/my-app");
    expect(await screen.findByRole("heading", { name: "my-app" })).toBeTruthy();

    let releaseDetail!: () => void;
    backend.workstreamGetHold = {
      name: "db-migration",
      promise: new Promise<void>((resolve) => {
        releaseDetail = resolve;
      }),
    };

    await user.click(screen.getByRole("link", { name: /db-migration/ }));
    // Placeholder detail still shows my-app while db-migration loads; status edits must stay blocked.
    expect(await screen.findByRole("heading", { name: "my-app" })).toBeTruthy();
    const pausedRadio = within(screen.getByRole("radiogroup", { name: "状态" })).getByRole<HTMLButtonElement>("radio", {
      name: "Paused",
    });
    expect(pausedRadio.disabled).toBe(true);
    await user.click(pausedRadio);
    expect(backend.lastPutWorkstream).toBeNull();

    releaseDetail();
    expect(await screen.findByRole("heading", { name: "db-migration" })).toBeTruthy();
    const nextPausedRadio = within(screen.getByRole("radiogroup", { name: "状态" })).getByRole<HTMLButtonElement>(
      "radio",
      {
        name: "Paused",
      },
    );
    expect(nextPausedRadio.disabled).toBe(false);
  });

  it("shows missing-status badge and lets clicking Active repair a workstream missing frontmatter status", async () => {
    backend.workstreams.push({
      name: "broken-ws",
      status: "active",
      summary: "Missing status in file",
    });
    backend.workstreamDocs["broken-ws"] = {
      name: "broken-ws",
      status: "active",
      summary: "Missing status in file",
      text: "---\nsummary: Missing status in file\n---\n\n## State\nNeeds status.\n",
      referencedPages: [],
    };
    const user = userEvent.setup();
    renderAt("/workstreams/broken-ws");

    expect(await screen.findByText("缺少状态")).toBeTruthy();
    const statusSwitch = screen.getByRole("radiogroup", { name: "状态" });
    const activeRadio = within(statusSwitch).getByRole("radio", { name: "Active" });
    expect(activeRadio.getAttribute("aria-checked")).toBe("false");

    await user.click(activeRadio);
    await waitFor(() => expect(backend.lastPutWorkstream).toEqual({ name: "broken-ws", status: "active" }));
  });

  it("filters pages by workstream and standalone, shows directional links and backlinks, sanitizes links, and handles missing pages", async () => {
    backend.pageDocs["cache-choice"] = {
      ...backend.pageDocs["cache-choice"],
      text: "---\ntitle: Cache Choice\nsummary: Use SQLite for local derived index\nupdated: 2026-11-05\n---\n\nSee [[deploy-notes|Deploy Guide]] and [bad](javascript:alert(1)) and [broken](tacit-page://%E0%A4%A).\n",
    };
    backend.pageDocs["deploy-notes"] = {
      ...backend.pageDocs["deploy-notes"],
      text: "---\ntitle: Deploy Notes\nsummary: Release archive packaging checklist\nupdated: 2026-11-02\n---\n\nRun smoke checks before tagging. See [[no-such-page|Missing Doc]].\n",
    };
    const user = userEvent.setup();
    renderAt("/pages");

    expect(await screen.findByRole("link", { name: "Deploy Guide" })).toBeTruthy();
    expect(screen.queryByRole("link", { name: "bad" })).toBeNull();
    expect(screen.getByText("broken")).toBeTruthy();

    // Header shows Copy Path, Copy Markdown, outgoing links section, and backlinks section
    expect(screen.getByRole("button", { name: "复制路径" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "复制原文" })).toBeTruthy();
    expect(screen.getByText("出链")).toBeTruthy();
    expect(screen.getByText("被引用")).toBeTruthy();
    expect(screen.getByRole("link", { name: "my-app" })).toBeTruthy();
    expect(screen.getByRole("link", { name: "Deploy Notes" })).toBeTruthy();

    // Scope filter pills filter by workstream and standalone without duplicating multi-referenced rows
    const scopeGroup = screen.getByRole("group", { name: "主线筛选" });
    const pageList = screen.getByRole("list", { name: "Pages 列表" });
    expect(within(pageList).getAllByRole("link", { name: /Cache Choice/ })).toHaveLength(1);
    const cacheRow = within(pageList).getByRole("link", { name: /Cache Choice/ });
    expect(within(cacheRow).getByText("my-app")).toBeTruthy();
    expect(within(cacheRow).getByText("db-migration")).toBeTruthy();

    await user.click(within(scopeGroup).getByRole("button", { name: "my-app" }));
    expect(within(pageList).getByRole("link", { name: /Cache Choice/ })).toBeTruthy();
    expect(within(pageList).queryByRole("link", { name: /Deploy Notes/ })).toBeNull();

    await user.click(within(scopeGroup).getByRole("button", { name: "db-migration" }));
    expect(within(pageList).getByRole("link", { name: /Cache Choice/ })).toBeTruthy();
    expect(within(pageList).queryByRole("link", { name: /Deploy Notes/ })).toBeNull();

    await user.click(within(scopeGroup).getByRole("button", { name: "独立页" }));
    expect(within(pageList).queryByRole("link", { name: /Cache Choice/ })).toBeNull();
    expect(within(pageList).getByRole("link", { name: /Deploy Notes/ })).toBeTruthy();

    await user.click(within(scopeGroup).getByRole("button", { name: "全部" }));
    expect(within(pageList).getByRole("link", { name: /Cache Choice/ })).toBeTruthy();
    expect(within(pageList).getByRole("link", { name: /Deploy Notes/ })).toBeTruthy();

    // Sort segmented control supports keyboard navigation
    const sortGroup = screen.getByRole("radiogroup", { name: "排序方式" });
    const updatedRadio = within(sortGroup).getByRole("radio", { name: "按更新时间" });
    const titleRadio = within(sortGroup).getByRole("radio", { name: "按标题" });
    expect(updatedRadio.tabIndex).toBe(0);
    expect(titleRadio.tabIndex).toBe(-1);
    updatedRadio.focus();
    await user.keyboard("{ArrowRight}");
    expect(titleRadio.getAttribute("aria-checked")).toBe("true");

    // Navigate via wikilink in body and verify incoming page backlink renders
    await user.click(screen.getByRole("link", { name: "Deploy Guide" }));
    expect(await screen.findByText(/Run smoke checks before tagging/)).toBeTruthy();
    expect(screen.getAllByText("被引用").length).toBeGreaterThan(0);

    // Filter pages locally, clear via search clear button, and return focus to search input
    const searchInput = screen.getByLabelText("过滤标题、slug 或摘要…");
    await user.type(searchInput, "SQLite");
    expect(within(pageList).getByRole("link", { name: /Cache Choice/ })).toBeTruthy();
    expect(within(pageList).queryByRole("link", { name: /Deploy Notes/ })).toBeNull();

    await user.click(screen.getByRole("button", { name: "清空搜索" }));
    expect(within(pageList).getByRole("link", { name: /Deploy Notes/ })).toBeTruthy();
    expect(document.activeElement).toBe(searchInput);

    // Navigating from a loaded page to a broken wikilink settles immediately into the missing-page state
    await user.click(screen.getByRole("link", { name: "Missing Doc" }));
    expect(await screen.findByText("未找到页面 [[no-such-page]]")).toBeTruthy();
  });

  it("shows empty placeholder instead of 0% on vector coverage ring when embedding is configured with zero raw chunks", async () => {
    backend.status = {
      ...backend.status,
      context: {
        ...backend.status.context,
        totalTranscripts: 0,
        embeddedChunks: 0,
        totalChunks: 0,
      },
    };
    renderAt("/");

    const devicePanel = await screen.findByLabelText("概览");
    expect(await within(devicePanel).findByText("暂无会话")).toBeTruthy();
    expect(within(devicePanel).queryByText("0%")).toBeNull();
  });

  it("filters raw sessions with multi-select pills, collapses tool groups, loads more lines, and deletes local sessions", async () => {
    const user = userEvent.setup();
    renderAt("/raw");

    expect(await screen.findByText("Turn number 1")).toBeTruthy();
    expect(screen.queryByText("Turn number 95")).toBeNull();

    // Outline rail immediately surfaces all 50 turns across the full 100-line session even before loading the tail
    const railTrigger = await screen.findByRole("button", { name: "提问 (50)" });
    await user.click(railTrigger);
    const outlineDialog = await screen.findByRole("dialog");
    expect(within(outlineDialog).getByText("Turn number 99")).toBeTruthy();
    await user.keyboard("{Escape}");

    // Load next chunk via bottom pill button (remaining count shown)
    await user.click(screen.getByRole("button", { name: "加载更多（剩余 20 条）" }));
    expect(await screen.findByText("Turn number 95")).toBeTruthy();

    const machineGroup = screen.getByRole("group", { name: "机器" });
    const clientGroup = screen.getByRole("group", { name: "客户端" });

    // Filter by machine pill
    await user.click(within(machineGroup).getByRole("button", { name: "dev-box" }));
    expect(screen.getByRole("link", { name: /Debug proxy timeouts/ })).toBeTruthy();
    expect(screen.queryByRole("link", { name: /Build new web interface/ })).toBeNull();
    await user.click(within(machineGroup).getByRole("button", { name: "dev-box" }));

    // Filter by client pill and ensure selecting a session preserves the active client query
    await user.click(within(clientGroup).getByRole("button", { name: "Codex" }));
    expect(screen.getByRole("link", { name: /Debug proxy timeouts/ })).toBeTruthy();
    expect(screen.queryByRole("link", { name: /Build new web interface/ })).toBeNull();
    await user.click(screen.getByRole("link", { name: /Debug proxy timeouts/ }));
    expect(screen.queryByRole("link", { name: /Build new web interface/ })).toBeNull();

    // Consecutive tool calls collapse into a native disclosure group with header expand-all toggle
    expect(await screen.findByText("Check proxy logs")).toBeTruthy();
    const toolSummary = screen.getByText("2 次工具调用").closest("summary");
    expect(toolSummary).toBeTruthy();
    // Same-minute tool calls render a single clock timestamp rather than a duplicated "HH:mm–HH:mm" range
    expect(toolSummary?.textContent).not.toContain("–");
    const toggleToolsBtn = screen.getByRole("button", { name: "展开工具 (2)" });
    expect(toggleToolsBtn.getAttribute("aria-expanded")).toBe("false");
    await user.click(toggleToolsBtn);
    expect(screen.getByRole("button", { name: "收起工具 (2)" }).getAttribute("aria-expanded")).toBe("true");

    // Remote-machine session cannot be deleted on this machine
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "删除会话" }).disabled).toBe(true);

    // Clear client filter and filter by text, then clear search with focus return
    await user.click(within(clientGroup).getByRole("button", { name: "Codex" }));
    const searchInput = screen.getByLabelText("过滤会话标题、项目或目录…");
    await user.type(searchInput, "proxy");
    expect(screen.getByRole("link", { name: /Debug proxy timeouts/ })).toBeTruthy();
    expect(screen.queryByRole("link", { name: /Build new web interface/ })).toBeNull();
    await user.click(screen.getByRole("button", { name: "清空搜索" }));
    expect(document.activeElement).toBe(searchInput);

    // Switch to local-machine session and delete it via confirmation dialog
    await user.click(screen.getByRole("link", { name: /Build new web interface/ }));
    expect(await screen.findByText("Turn number 1")).toBeTruthy();
    const deleteBtn = screen.getByRole("button", { name: "删除会话" });
    expect((deleteBtn as HTMLButtonElement).disabled).toBe(false);
    await user.click(deleteBtn);
    await user.click(await screen.findByRole("button", { name: "确认删除" }));

    await waitFor(() => expect(backend.lastClearRawBody).toEqual({ id: "workstation/claude/2026-11/s1" }));
    expect(await screen.findByText("已删除该会话")).toBeTruthy();
    await waitFor(() => expect(screen.queryByRole("link", { name: /Build new web interface/ })).toBeNull());
  });

  it("handles grouped settings edits, client modal editing, probe output, 409 reload, save, restart polling and log filtering", async () => {
    const user = userEvent.setup();
    renderAt("/settings");

    const settingsNav = await screen.findByRole("navigation", { name: "设置分组" });

    // General / Identity section loads by default
    const descInput = await screen.findByLabelText("本机说明");
    await user.clear(descInput);
    await user.type(descInput, "Updated dev box");

    // Switch to Behavior section and verify topK / abstainThreshold allow free keyboard editing
    await user.click(within(settingsNav).getByRole("button", { name: "同步与策略" }));
    const abstainInput = await screen.findByLabelText("决策弃答阈值");
    await user.clear(abstainInput);
    await user.type(abstainInput, "0.75");
    expect((abstainInput as HTMLInputElement).value).toBe("0.75");

    // Switch to Clients section and open two-step Add Client dialog
    await user.click(within(settingsNav).getByRole("button", { name: "客户端接入" }));
    await user.click(await screen.findByRole("button", { name: "新增客户端" }));
    const pickerDialog = await screen.findByRole("dialog");
    expect(within(pickerDialog).getByRole("button", { name: "自定义" })).toBeTruthy();

    // Typing into custom client name must not immediately alert untouched required contextFile
    await user.click(within(pickerDialog).getByRole("button", { name: "自定义" }));
    await user.type(within(pickerDialog).getByLabelText("客户端标识"), "my-ide");
    expect(within(pickerDialog).queryByRole("alert")).toBeNull();
    await user.click(within(pickerDialog).getByRole("button", { name: "返回选择" }));

    // Add Codex preset so we have 2 clients, then ensure editing the earlier client detects shared-file conflict with later client
    await user.click(within(pickerDialog).getByRole("button", { name: "Codex" }));
    expect(within(pickerDialog).getByLabelText<HTMLInputElement>("上下文文件路径").value).toBe("~/.codex/AGENTS.md");
    await user.click(within(pickerDialog).getByRole("button", { name: "添加" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    await user.click(screen.getByRole("button", { name: "编辑客户端 claude" }));
    const editDialog = await screen.findByRole("dialog");
    const contextFileInput = within(editDialog).getByLabelText("上下文文件路径");
    await user.clear(contextFileInput);
    await user.type(contextFileInput, "~/.codex/AGENTS.md");
    await user.click(within(editDialog).getByRole("button", { name: "确定" }));
    expect(await within(editDialog).findByText("与另一客户端共用同一上下文文件。")).toBeTruthy();
    expect(screen.getByRole("dialog")).toBeTruthy();

    // Restore valid path and update capture command cleanly
    await user.clear(contextFileInput);
    await user.type(contextFileInput, "~/.claude/CLAUDE.md");
    const captureInput = within(editDialog).getByLabelText("采集插件命令");
    await user.clear(captureInput);
    await user.type(captureInput, "python3{enter}/opt/plugins/claude.py{enter}--sessions-dir{enter}~/.claude/custom");
    await user.click(within(editDialog).getByRole("button", { name: "确定" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    // Switch to Models section, probe embedding model and confirm editing URL clears stale probe output
    await user.click(within(settingsNav).getByRole("button", { name: "辅助模型" }));
    const probeButtons = await screen.findAllByRole("button", { name: "探活测试" });
    await user.click(probeButtons[0]);
    expect(await screen.findByText(/bge-m3.*42 ms/)).toBeTruthy();
    const embedUrl = screen.getAllByLabelText("接口 URL")[0];
    await user.type(embedUrl, " ");
    await user.type(embedUrl, "/extra");
    expect(screen.queryByText(/bge-m3.*42 ms/)).toBeNull();
    await user.clear(embedUrl);
    await user.type(embedUrl, "http://127.0.0.1:8000/v1");

    // Non-ConfigChanged 409 (e.g. MarkersBroken) must show real server error, not conflict dialog
    backend.markersBrokenOnce = true;
    await user.click(screen.getByRole("button", { name: "保存" }));
    expect(await screen.findByText("Managed block markers are damaged")).toBeTruthy();
    expect(screen.queryByText("配置文件已在别处被修改")).toBeNull();

    // Trigger genuine ConfigChanged 409 conflict, reload, then save cleanly
    backend.conflictOnce = true;
    await user.click(screen.getByRole("button", { name: "保存" }));
    expect(await screen.findByText("配置文件已在别处被修改")).toBeTruthy();

    await user.click(screen.getByRole("button", { name: "重载最新配置" }));
    await waitFor(() => expect(screen.queryByText("配置文件已在别处被修改")).toBeNull());

    await user.click(screen.getByRole("button", { name: "保存" }));
    expect(await screen.findByText("部分更改需要重启服务才能生效。")).toBeTruthy();

    // Trigger in-process restart and verify generation advances
    await user.click(screen.getByRole("button", { name: "立即重启服务" }));
    expect(await screen.findByText("服务已完成热重启。")).toBeTruthy();
    expect(backend.status.generation).toBe(2);

    // Switch to Logs section and verify radiogroup filtering
    await user.click(within(settingsNav).getByRole("button", { name: /运行日志/ }));
    expect(await screen.findByText(/Slow sync/)).toBeTruthy();
    expect(screen.getByText(/Probe timeout/)).toBeTruthy();

    const logFilterGroup = screen.getByRole("radiogroup", { name: "日志级别过滤" });
    await user.click(within(logFilterGroup).getByRole("radio", { name: "仅错误" }));
    expect(screen.queryByText(/Slow sync/)).toBeNull();
    expect(screen.getByText(/Probe timeout/)).toBeTruthy();
  });

  it("displays version, copies paths, and confirms/cancels Clear Raw in Settings Maintenance section", async () => {
    const user = userEvent.setup();
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", {
      configurable: true,
      value: { writeText },
    });

    renderAt("/settings#about");

    const aboutHeading = await screen.findByRole("heading", { name: "数据与维护" });
    const aboutSection = aboutHeading.closest("section");
    if (!aboutSection) throw new Error("Expected About section wrapper.");
    expect(await within(aboutSection).findByText("v2.1.0")).toBeTruthy();
    expect(within(aboutSection).queryByRole("button", { name: "检查更新" })).toBeNull();

    await user.click(screen.getByRole("button", { name: "复制 config.yaml 路径" }));
    expect(writeText).toHaveBeenCalledWith("/home/dev/.tacit/config.yaml");

    // Cancel Clear Raw first
    await user.click(within(aboutSection).getByRole("button", { name: "清空" }));
    const dialog = await screen.findByRole("alertdialog");
    await user.click(within(dialog).getByRole("button", { name: "取消" }));
    expect(backend.clearRawCalled).toBe(0);

    // Confirm Clear Raw
    await user.click(within(aboutSection).getByRole("button", { name: "清空" }));
    const dialog2 = await screen.findByRole("alertdialog");
    await user.click(within(dialog2).getByRole("button", { name: "确认清空" }));
    expect(await screen.findByText("已清空 12 个原始会话文件")).toBeTruthy();
    expect(backend.clearRawCalled).toBe(1);
  });

  it("folds interleaved duplicate log entries in latest-timestamp order and expands all timestamps", async () => {
    const user = userEvent.setup();
    const today = dateKey(new Date());
    const t1 = `${today}T08:10:00Z`;
    const t2 = `${today}T09:30:00Z`;
    const t3 = `${today}T14:30:00Z`;
    backend.logDays = {
      [today]: {
        date: today,
        today,
        next: 0,
        entries: [
          { time: t1, level: "warning", message: "Warning A repeated" },
          { time: t2, level: "error", message: "Error B middle" },
          { time: t3, level: "warning", message: "Warning A repeated" },
        ],
      },
    };

    renderAt("/settings#logs");

    const logsHeading = await screen.findByRole("heading", { name: "运行日志" });
    const logsSection = logsHeading.closest("section");
    if (!logsSection) throw new Error("Expected Logs section wrapper.");
    await within(logsSection).findByText("Error B middle");

    const items = within(logsSection).getAllByRole("listitem");
    expect(items).toHaveLength(2);
    expect(within(items[0]).getByText("Error B middle")).toBeTruthy();
    expect(within(items[1]).getByText("Warning A repeated")).toBeTruthy();
    expect(within(items[1]).getByText(formatClock(t3))).toBeTruthy();

    const expandBtn = within(items[1]).getByRole("button", { name: "展开其余 1 条相同记录" });
    expect(within(expandBtn).getByText("×2")).toBeTruthy();
    await user.click(expandBtn);
    expect(within(items[1]).getByText(formatClock(t1))).toBeTruthy();
    expect(within(items[1]).getAllByText(formatClock(t3))).toHaveLength(2);
  });

  it("resets to identity section when navigating to /settings without hash and exposes warning count on logs nav button", async () => {
    const user = userEvent.setup();
    renderAt("/settings#logs");

    await screen.findByRole("heading", { name: "运行日志" });
    const settingsNav = screen.getByRole("navigation", { name: "设置分组" });
    expect(await within(settingsNav).findByRole("button", { name: /运行日志.*2 条今日日志告警/ })).toBeTruthy();

    const topNav = screen.getByRole("navigation", { name: "主导航" });
    await user.click(within(topNav).getByRole("link", { name: /设置/ }));
    expect(await screen.findByRole("heading", { name: "常规与服务" })).toBeTruthy();
  });

  it("asks before in-app navigation drops unsaved settings edits", async () => {
    const user = userEvent.setup();
    renderAt("/settings");

    const descInput = await screen.findByLabelText("本机说明");
    await user.type(descInput, " edited");
    expect(await screen.findByText("1 项未保存更改")).toBeTruthy();

    await user.click(screen.getByRole("link", { name: /Persona/ }));
    const dialog = await screen.findByRole("alertdialog");
    expect(within(dialog).getByText("还有 1 项更改未保存，离开后这些更改会丢失。")).toBeTruthy();
    await user.click(within(dialog).getByRole("button", { name: "继续编辑" }));
    await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull());
    expect(screen.getByLabelText<HTMLInputElement>("本机说明").value).toMatch(/ edited$/);

    await user.click(screen.getByRole("link", { name: /Persona/ }));
    await user.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "放弃并离开" }));
    await waitFor(() => expect(screen.queryByLabelText("本机说明")).toBeNull());
  });

  it("flags a workstream whose front matter status is not a known value", async () => {
    backend.workstreams = [{ name: "my-app", status: "blocked", summary: "Ship clean web UI" }];
    backend.workstreamDocs["my-app"] = {
      ...backend.workstreamDocs["my-app"],
      text: "---\nstatus: blocked\nsummary: Ship clean web UI\n---\n\n## State\nStuck.\n",
    };
    renderAt("/workstreams/my-app");

    const badge = await screen.findByText(/blocked/);
    expect(badge.className).toContain("status-warn");
    const group = screen.getByRole("radiogroup", { name: "状态" });
    expect(within(group).queryByRole("radio", { checked: true })).toBeNull();
  });

  it("persists light/dark theme toggle", async () => {
    const user = userEvent.setup();
    renderAt("/");
    await screen.findByText("workstation");

    const toggle = screen.getByRole("switch", { name: "切换明暗主题" });
    await user.click(toggle);
    expect(window.localStorage.getItem("tacit-theme")).toBe("dark");
    expect(document.documentElement.classList.contains("dark")).toBe(true);
    expect(document.querySelector<HTMLMetaElement>('meta[name="color-scheme"]')?.content).toBe("dark");

    await user.click(toggle);
    expect(window.localStorage.getItem("tacit-theme")).toBe("light");
    expect(document.documentElement.classList.contains("dark")).toBe(false);
    expect(document.querySelector<HTMLMetaElement>('meta[name="color-scheme"]')?.content).toBe("light");
  });

  it("renders JSON null lines in Raw without crashing", async () => {
    const id = backend.rawSessions[0].id;
    backend.rawLines[id] = [
      "null",
      JSON.stringify({ role: "user", text: "Survived null line", ts: "2026-11-12T10:00:00Z" }),
    ];
    renderAt("/raw");
    expect(await screen.findByText("Survived null line")).toBeTruthy();
    expect(screen.getByText("null")).toBeTruthy();
  });

  it("surfaces capture plugin errors in DeviceStatusCard, scan toast, and Overview notices popover", async () => {
    const user = userEvent.setup();
    backend.status = {
      ...backend.status,
      clients: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          injected: true,
          captured: true,
          capture: {
            lastRunAt: "2026-11-12T10:00:00.000Z",
            lastOkAt: "2026-11-12T09:00:00.000Z",
            lastCapturedAt: "2026-11-12T08:00:00.000Z",
            lastError: "Plugin exited with code 2: KeyError: 'messages'",
          },
        },
      ],
    };
    backend.scanReply = {
      added: 0,
      updated: 0,
      waiting: 0,
      skipped: 0,
      redactions: 0,
      clients: [
        {
          client: "claude",
          added: 0,
          updated: 0,
          waiting: 0,
          skipped: 0,
          redactions: 0,
          error: "Plugin exited with code 2: KeyError: 'messages'",
        },
      ],
    };

    renderAt("/");

    // Device status card surfaces capture error in the bottom notice bar and expands extra notices in a popover.
    const devicePanel = await screen.findByLabelText("概览");
    expect(await within(devicePanel).findByText("Claude Code 采集异常")).toBeTruthy();
    const moreNoticesBtn = await within(devicePanel).findByRole("button", { name: "查看其余 1 项运行提醒" });
    await user.click(moreNoticesBtn);
    const noticesDialog = await screen.findByRole("dialog");
    expect(within(noticesDialog).getByText("今日有 2 条服务日志告警")).toBeTruthy();
    await user.click(within(noticesDialog).getByRole("button", { name: "关闭" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    // Manual scan button in DeviceStatusCard quick actions surfaces plugin error toast and invalidates logs queries.
    const logsBeforeScan = backend.logsGetCount;
    const actionsGroup = within(devicePanel).getByRole("group", { name: "服务快捷操作" });
    await user.click(within(actionsGroup).getByRole("button", { name: "扫描会话" }));
    expect(await screen.findByText(/采集失败：Claude Code（Plugin exited with code 2/)).toBeTruthy();
    await waitFor(() => expect(backend.logsGetCount).toBeGreaterThan(logsBeforeScan));

    // Updated-only scan reports updated count cleanly.
    backend.scanReply = {
      added: 0,
      updated: 2,
      waiting: 0,
      skipped: 0,
      redactions: 0,
      clients: [{ client: "claude", added: 0, updated: 2, waiting: 0, skipped: 0, redactions: 0, error: null }],
    };
    await user.click(within(actionsGroup).getByRole("button", { name: "扫描会话" }));
    expect(await screen.findByText("更新采集 2 段会话")).toBeTruthy();

    // Clicking the logs link in the notice bar navigates directly to Settings logs section.
    await user.click(within(devicePanel).getByRole("link", { name: "查看日志" }));
    expect(await screen.findByRole("radiogroup", { name: "日志级别过滤" })).toBeTruthy();
  });

  it("renders multiple directional links and backlinks alongside a TOC popover on long Pages", async () => {
    const user = userEvent.setup();
    backend.pageDocs["cache-choice"] = {
      slug: "cache-choice",
      title: "Cache Choice",
      summary: "Long reference page",
      updated: "2026-11-05",
      text: [
        "---",
        "title: Cache Choice",
        "summary: Long reference page",
        "updated: 2026-11-05",
        "---",
        "",
        "## Architecture",
        "Visit [Docs](https://example.com/docs) for details.",
        "",
        "### Storage Layout",
        "Stored locally.",
        "",
        "## Trade-offs",
        "Fast reads.",
      ].join("\n"),
      links: [
        { slug: "deploy-notes", title: "Deploy Notes", summary: "Release checklist" },
        { slug: "p3", title: "Page Three", summary: "" },
        { slug: "p4", title: "Page Four", summary: "" },
        { slug: "p5", title: "Page Five", summary: "" },
      ],
      referencedBy: {
        workstreams: [{ name: "my-app", status: "active", summary: "Ship clean web UI" }],
        pages: [{ slug: "p6", title: "Page Six", summary: "Caller note" }],
      },
    };

    renderAt("/pages/cache-choice");

    expect(await screen.findByRole("link", { name: "Page Five" })).toBeTruthy();
    expect(screen.getByRole("link", { name: "my-app" })).toBeTruthy();
    expect(screen.getByRole("link", { name: "Page Six" })).toBeTruthy();

    // Long page with >= 3 h2/h3 headings shows TOC popover with deterministic heading anchors.
    const tocBtn = screen.getByRole("button", { name: "目录" });
    await user.click(tocBtn);
    const tocNav = await screen.findByRole("navigation", { name: "本页目录" });
    expect(within(tocNav).getByRole("button", { name: "Architecture" })).toBeTruthy();
    expect(within(tocNav).getByRole("button", { name: "Storage Layout" })).toBeTruthy();
    expect(within(tocNav).getByRole("button", { name: "Trade-offs" })).toBeTruthy();
  });

  it("collapses long user turns and provides prompt navigation in Raw, and reverses Workstream logs on toggle", async () => {
    const user = userEvent.setup();
    const id = backend.rawSessions[0].id;
    const longPrompt = Array.from({ length: 14 }, (_, i) => `Error trace line ${i + 1}`).join("\n");
    backend.rawLines[id] = [
      JSON.stringify({ ts: "2026-11-12T09:00:00Z", role: "user", text: longPrompt }),
      JSON.stringify({
        ts: "2026-11-12T09:01:00Z",
        role: "assistant",
        text: "Complexity is $O(n^2)$ and costs $10 to $20.",
      }),
      JSON.stringify({ ts: "2026-11-12T09:02:00Z", role: "user", text: "Follow-up question" }),
    ];

    renderAt(`/raw/${id}`);

    // Long user prompt renders collapsed with an expand/collapse toggle
    const expandBtn = await screen.findByRole("button", { name: "展开全文" });
    expect(expandBtn.getAttribute("aria-expanded")).toBe("false");
    await user.click(expandBtn);
    expect(screen.getByRole("button", { name: "收起" }).getAttribute("aria-expanded")).toBe("true");

    // Prompt navigation rail lists all loaded/outline turns and can jump straight to an unloaded turn
    await user.click(screen.getByRole("button", { name: "提问 (2)" }));
    const navDialog = await screen.findByRole("dialog");
    expect(within(navDialog).getByText("Follow-up question")).toBeTruthy();

    // Workstreams Log order toggle reverses entry sequence
    backend.workstreamDocs["my-app"] = {
      ...backend.workstreamDocs["my-app"],
      text: [
        "---",
        "status: active",
        "summary: Ship clean web UI",
        "---",
        "",
        "## Log",
        "- 2026-11-01: First milestone.",
        "- 2026-11-05: Latest milestone.",
      ].join("\n"),
    };
    await user.click(screen.getByRole("link", { name: "Workstreams" }));
    const orderToggle = await screen.findByRole("button", { name: "切换为最新记录在前" });
    const firstItems = screen.getAllByText(/milestone\./);
    expect(firstItems[0]?.textContent).toContain("First milestone.");

    await user.click(orderToggle);
    const reversedItems = screen.getAllByText(/milestone\./);
    expect(reversedItems[0]?.textContent).toContain("Latest milestone.");
  });

  it("closes the ActivityHeatmap popover when clicking the selected day cell again", async () => {
    const user = userEvent.setup();
    renderAt("/");

    const heatmap = await screen.findByLabelText("近半年记忆活跃热力图");
    const today = dateKey(new Date());
    const todayCell = within(heatmap).getByRole("button", { name: new RegExp(`^${today}`) });

    await user.click(todayCell);
    const dayPopover = await screen.findByRole("dialog");
    expect(within(dayPopover).getByText("Build new web interface")).toBeTruthy();

    await user.click(todayCell);
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("loads out-of-page turns via prompt navigation and scrolls the active pane to the bottom when ending on tools", async () => {
    const user = userEvent.setup();
    const id = backend.rawSessions[0].id;
    const lines = Array.from({ length: 170 }, (_, i) => {
      const lineNum = i + 1;
      if (lineNum === 165) {
        return JSON.stringify({ ts: "2026-11-12T11:00:00Z", role: "user", text: "Late target prompt" });
      }
      if (lineNum >= 169) {
        return JSON.stringify({ ts: "2026-11-12T11:05:00Z", role: "tool", summary: `tool-tail-${lineNum}` });
      }
      return JSON.stringify({
        ts: "2026-11-12T09:00:00Z",
        role: i % 2 === 0 ? "user" : "assistant",
        text: `Cross-page turn ${lineNum}`,
      });
    });
    backend.rawSessions[0] = { ...backend.rawSessions[0], entries: lines.length };
    backend.rawLines[id] = lines;

    renderAt(`/raw/${id}`);

    expect(await screen.findByText("Cross-page turn 1")).toBeTruthy();
    expect(screen.queryByText("Late target prompt")).toBeNull();

    // Open prompt outline rail and click a prompt beyond the initial 80-line page
    await user.click(await screen.findByRole("button", { name: /^提问 \(/ }));
    const navDialog = await screen.findByRole("dialog");
    await user.click(within(navDialog).getByRole("button", { name: /Late target prompt/ }));

    expect(await screen.findByText("Late target prompt")).toBeTruthy();
    const crossPageFetch = fetchSpy.mock.calls.find(([input]) => {
      const rawUrl = typeof input === "string" ? input : input instanceof URL ? input.toString() : input.url;
      const url = new URL(rawUrl, "http://localhost");
      return url.pathname === "/api/raw/lines" && Number(url.searchParams.get("from")) > 80;
    });
    expect(crossPageFetch).toBeTruthy();
    const crossPageUrl = new URL(
      typeof crossPageFetch![0] === "string"
        ? crossPageFetch![0]
        : crossPageFetch![0] instanceof URL
          ? crossPageFetch![0].toString()
          : crossPageFetch![0].url,
      "http://localhost",
    );
    expect(Number(crossPageUrl.searchParams.get("from"))).toBe(81);
    expect(Number(crossPageUrl.searchParams.get("limit"))).toBeGreaterThanOrEqual(164);

    // Ensure "跳至末尾" scrolls the active [data-split-scroll] container to scrollHeight even when ending with ToolGroupRow
    const tailTool = await screen.findByText("2 次工具调用");
    const scrollContainer = tailTool.closest<HTMLElement>("[data-split-scroll]");
    expect(scrollContainer).toBeTruthy();
    Object.defineProperty(scrollContainer!, "scrollHeight", { configurable: true, value: 2400 });
    const scrollToMock = vi.fn();
    Object.defineProperty(scrollContainer!, "scrollTo", { configurable: true, value: scrollToMock });

    await user.click(screen.getByRole("button", { name: /^提问 \(/ }));
    const navDialog2 = await screen.findByRole("dialog");
    await user.click(within(navDialog2).getByRole("button", { name: "跳至末尾" }));

    await waitFor(() => expect(scrollToMock).toHaveBeenCalledWith(expect.objectContaining({ top: 2400 })));
  });

  it("renders valid inline math with KaTeX while preserving currency dollar amounts as plain text", async () => {
    const id = backend.rawSessions[0].id;
    backend.rawLines[id] = [
      JSON.stringify({ ts: "2026-11-12T09:00:00Z", role: "user", text: "Show complexity and cost" }),
      JSON.stringify({
        ts: "2026-11-12T09:01:00Z",
        role: "assistant",
        text: "Complexity is $O(n^2)$ and price is $10 to $20.",
      }),
    ];

    const { container } = renderAt(`/raw/${id}`);

    expect(await screen.findByText(/price is \$10 to \$20\./)).toBeTruthy();
    await waitFor(() => {
      const mathNode = container.querySelector(".prose-math-inline .katex");
      expect(mathNode).toBeTruthy();
    });
    const mathNodes = container.querySelectorAll(".prose-math-inline");
    expect(mathNodes).toHaveLength(1);
    expect(mathNodes[0]?.textContent).not.toContain("10 to");
  });

  it("treats 400 invalid transcript id as missing without retrying or keeping stale content", async () => {
    const validId = backend.rawSessions[0].id;
    backend.rawLines[validId] = [
      JSON.stringify({ ts: "2026-11-12T09:00:00Z", role: "user", text: "Loaded valid session prompt" }),
      JSON.stringify({ ts: "2026-11-12T09:01:00Z", role: "assistant", text: "Loaded valid session reply" }),
    ];

    const { router } = renderAt(`/raw/${validId}`);
    expect(await screen.findByText("Loaded valid session reply")).toBeTruthy();

    await router.navigate("/raw/invalid-id");

    expect(await screen.findByText(/未找到|不存在/)).toBeTruthy();
    expect(screen.queryByText("Loaded valid session reply")).toBeNull();

    const invalidLineCalls = fetchSpy.mock.calls.filter(([input]) => {
      const rawUrl = typeof input === "string" ? input : input instanceof URL ? input.toString() : input.url;
      const url = new URL(rawUrl, "http://localhost");
      return url.pathname === "/api/raw/lines" && url.searchParams.get("id") === "invalid-id";
    });
    const invalidOutlineCalls = fetchSpy.mock.calls.filter(([input]) => {
      const rawUrl = typeof input === "string" ? input : input instanceof URL ? input.toString() : input.url;
      const url = new URL(rawUrl, "http://localhost");
      return url.pathname === "/api/raw/outline" && url.searchParams.get("id") === "invalid-id";
    });
    expect(invalidLineCalls).toHaveLength(1);
    expect(invalidOutlineCalls).toHaveLength(1);
  });
});
