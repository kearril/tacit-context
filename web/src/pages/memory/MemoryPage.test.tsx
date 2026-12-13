import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import type { components } from "../../api/schema";
import { copy } from "../../copy";
import { getPaperScene, resetPaperScene } from "../../lib/paper-world";
import { fakeMemory } from "./fake-memory";
import { MemoryPage } from "./MemoryPage";

const text = copy.memory;

// jsdom lays nothing out: no IntersectionObserver and no scrolling. The reader's sentinel is reported as seen by hand.
let seen: (() => void) | null = null;
const scrolledTo: string[] = [];

beforeEach(() => {
  seen = null;
  scrolledTo.length = 0;
  vi.stubGlobal(
    "IntersectionObserver",
    class {
      constructor(private readonly report: (entries: { isIntersecting: boolean }[]) => void) {}
      observe() {
        seen = () => this.report([{ isIntersecting: true }]);
      }
      disconnect() {
        seen = null;
      }
    },
  );
  Element.prototype.scrollIntoView = function (this: Element) {
    scrolledTo.push(this.id);
  };
  // Only the clock is fixed, so same-year date formatting has a stable today; timers stay real for user events.
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date("2026-12-09T12:00:00"));
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

function open(path: string) {
  const queries = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createMemoryRouter([{ path: "/memory/*", element: <MemoryPage /> }], { initialEntries: [path] });
  render(
    <QueryClientProvider client={queries}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return router;
}

test("the memory page opens on the persona, and an unknown part leads back to it", async () => {
  fakeMemory();
  const router = open("/memory");
  expect(await screen.findByText(text.persona.lead)).toBeTruthy();
  expect(router.state.location.pathname).toBe("/memory/persona");

  await router.navigate("/memory/nothing-here");
  await waitFor(() => expect(router.state.location.pathname).toBe("/memory/persona"));
});

test("each tab has its own address", async () => {
  fakeMemory();
  const router = open("/memory/persona");
  await screen.findByText(text.persona.lead);
  const tabs = screen.getByRole("navigation", { name: text.sections });
  for (const [name, path] of [
    [text.tabs.workstreams, "/memory/workstreams"],
    [text.tabs.pages, "/memory/pages"],
    [text.tabs.raw, "/memory/raw"],
    [text.tabs.persona, "/memory/persona"],
  ] as const) {
    await userEvent.click(within(tabs).getByRole("link", { name }));
    expect(router.state.location.pathname).toBe(path);
  }
});

test("a page or workstream that does not exist says so", async () => {
  fakeMemory();
  const router = open("/memory/pages/nope");
  expect(await screen.findByText(text.pages.notFound("nope"))).toBeTruthy();
  await router.navigate("/memory/workstreams/nope");
  expect(await screen.findByText(text.workstreams.notFound("nope"))).toBeTruthy();
});

test("the persona shows its four standing parts by their own names, with the scope a rule holds in", async () => {
  fakeMemory();
  open("/memory/persona");
  await screen.findByText(text.persona.lead);
  // About me opens the page in the user's own voice; the rules follow in their usual order.
  const parts = screen
    .getAllByRole("heading", { level: 2 })
    .map((heading) =>
      ["About me", "Must", "Defaults", "Capabilities", "Domain"].find((name) => heading.textContent?.startsWith(name)),
    );
  expect(parts).toEqual(["About me", "Must", "Defaults", "Capabilities", "Domain"]);

  const scope = screen.getByLabelText(text.persona.onlyOn);
  expect(scope.textContent).toContain("workstation");
  expect(scope.textContent).toContain(`claude${text.persona.or}omp`);
  expect(scope.textContent).not.toContain("只在");
  // Brand icon image renders for known SVG-backed clients such as claude.
  expect(scope.querySelector("img")).not.toBeNull();
  expect(screen.getByText("Keep output short.")).toBeTruthy();

  // Only Must uses a pinned PaperCard on the left; Defaults and Capabilities sit directly on the dotted paper.
  expect(screen.getByRole("heading", { level: 2, name: "Must" }).closest(".pen-card")).not.toBeNull();
  expect(screen.getByRole("heading", { level: 2, name: "Defaults" }).closest(".pen-card")).toBeNull();
  expect(screen.getByRole("heading", { level: 2, name: "Capabilities" }).closest(".pen-card")).toBeNull();
});

test("a domain's rules stay folded until opened", async () => {
  fakeMemory();
  open("/memory/persona");
  const domain = await screen.findByRole("button", { name: /network-proxy/ });
  expect(domain.getAttribute("aria-expanded")).toBe("false");
  expect(domain.textContent).toContain("TriggerWhen editing proxy rules.");
  await userEvent.click(domain);
  expect(domain.getAttribute("aria-expanded")).toBe("true");
  expect(screen.getByText("Check the exit address after every change.")).toBeTruthy();
});

test("without a persona file the page says how to make one", async () => {
  const memory = fakeMemory();
  memory.persona = null;
  open("/memory/persona");
  expect(await screen.findByText(text.persona.missing)).toBeTruthy();
});

test("a persona file with nothing in it says so", async () => {
  const memory = fakeMemory();
  memory.persona = "# Persona\n\n## Must\n\n## Defaults\n";
  open("/memory/persona");
  expect(await screen.findByText(text.persona.empty)).toBeTruthy();
});

test("workstreams are grouped by status, and the finished ones stay folded", async () => {
  fakeMemory();
  open("/memory/workstreams");
  const list = await screen.findByRole("navigation", { name: text.tabs.workstreams });
  const folded = (name: RegExp) => within(list).getByRole("link", { name }).closest("[inert]") !== null;
  await within(list).findByRole("link", { name: /tacit/ });
  expect([folded(/tacit/), folded(/arena/), folded(/blog/)]).toEqual([false, false, true]);

  await userEvent.click(within(list).getByRole("button", { name: new RegExp(text.workstreams.statuses.done ?? "") }));
  expect(folded(/blog/)).toBe(false);
});

test("a workstream shows its sections and its log newest first", async () => {
  fakeMemory();
  open("/memory/workstreams/tacit");
  expect(await screen.findByText("Building the memory page.")).toBeTruthy();
  expect(screen.getByRole("heading", { name: "Experiments" })).toBeTruthy();
  const log = screen.getByRole("heading", { name: text.workstreams.log }).closest("section");
  const entries = within(log as HTMLElement)
    .getAllByRole("listitem")
    .map((item) => item.textContent);
  expect(entries[0]).toContain("Settings page done.");
  expect(entries[1]).toContain("Started.");
});

test("changing a workstream's status sends it to the service and says it is done", async () => {
  const memory = fakeMemory();
  open("/memory/workstreams/tacit");
  await screen.findByText("Building the memory page.");
  await userEvent.click(screen.getByRole("button", { name: text.workstreams.status }));
  const paused = text.workstreams.statuses.paused ?? "";
  await userEvent.click(screen.getByRole("menuitem", { name: text.workstreams.setStatus(paused) }));

  expect(await screen.findByText(text.workstreams.statusChanged(paused))).toBeTruthy();
  expect(memory.sentTo("PUT", "/api/workstreams/tacit").map((sent) => sent.body)).toEqual([{ status: "paused" }]);
  const group = (name: string) =>
    within(screen.getByRole("navigation", { name: text.tabs.workstreams }))
      .getByRole("link", { name: new RegExp(name) })
      .closest("section");
  await waitFor(() => expect(group("tacit")).toBe(group("arena")));
});

test("a status change the service turns down says why, and the status stays", async () => {
  const memory = fakeMemory();
  memory.on.set("PUT /api/workstreams/tacit", () => ({
    status: 409,
    body: { error: "Conflict", message: "the file changed" },
  }));
  open("/memory/workstreams/tacit");
  await screen.findByText("Building the memory page.");
  await userEvent.click(screen.getByRole("button", { name: text.workstreams.status }));
  await userEvent.click(
    screen.getByRole("menuitem", { name: text.workstreams.setStatus(text.workstreams.statuses.done ?? "") }),
  );

  expect(await screen.findByText(text.workstreams.statusFailed("the file changed"))).toBeTruthy();
  expect(memory.workstreams.get("tacit")).toContain("status: active");
});

test("the way back from a workstream opened from the list goes back to the list as it was", async () => {
  fakeMemory();
  const router = open("/memory/workstreams");
  const list = await screen.findByRole("navigation", { name: text.tabs.workstreams });
  await userEvent.click(within(list).getByRole("link", { name: /arena/ }));
  await screen.findByText("Waiting.");
  const before = router.state.historyAction;
  await userEvent.click(screen.getByRole("link", { name: text.back }));
  await waitFor(() => expect(router.state.location.pathname).toBe("/memory/workstreams"));
  expect([before, router.state.historyAction]).toEqual(["PUSH", "POP"]);
});

function listed() {
  const list = screen.getByRole("navigation", { name: text.tabs.pages });
  return within(list)
    .queryAllByRole("link")
    .map((link) => link.getAttribute("href"));
}

test("pages are listed newest updated first with summaries", async () => {
  fakeMemory();
  open("/memory/pages");
  await screen.findByText(text.pages.count(4, 4));
  expect(listed()).toEqual(["/memory/pages/cache", "/memory/pages/pwsh", "/memory/pages/crlf", "/memory/pages/redis"]);
  const list = screen.getByRole("navigation", { name: text.tabs.pages });
  expect(list.textContent).toContain("Moved session cache to Valkey.");
});

test("after opening one page after another beside the list, the way back goes to the list in one step", async () => {
  fakeMemory();
  const router = open("/memory/pages");
  const list = await screen.findByRole("navigation", { name: text.tabs.pages });
  await userEvent.click(within(list).getByRole("link", { name: /Cache uses Valkey/ }));
  await screen.findByRole("heading", { name: "Cache uses Valkey" });
  await userEvent.click(within(list).getByRole("link", { name: /Use PowerShell 7/ }));
  await screen.findByRole("heading", { name: "Use PowerShell 7" });

  await userEvent.click(screen.getAllByRole("link", { name: text.back })[0] as HTMLElement);
  await waitFor(() => expect(router.state.location.pathname).toBe("/memory/pages"));
  expect(router.state.historyAction).toBe("POP");
});

test("filters that leave nothing say so, and clearing them brings the pages back", async () => {
  fakeMemory();
  open("/memory/pages");
  await screen.findByText(text.pages.count(4, 4));
  await userEvent.type(screen.getByRole("searchbox", { name: text.filter }), "nothing like this");
  expect(await screen.findByText(text.pages.noMatch)).toBeTruthy();
  await userEvent.click(screen.getByRole("button", { name: copy.memory.clearFilters }));
  await waitFor(() => expect(listed()).toHaveLength(4));
});

test("pages filter by words in the title, slug or summary", async () => {
  fakeMemory();
  open("/memory/pages");
  await screen.findByText(text.pages.count(4, 4));

  await userEvent.type(screen.getByRole("searchbox", { name: text.filter }), "utf-8");
  await waitFor(() => expect(listed()).toEqual(["/memory/pages/pwsh"]));
});

test("a page's wikilinks lead to other pages", async () => {
  fakeMemory();
  open("/memory/pages/cache");
  await screen.findByRole("heading", { name: "Cache uses Valkey" });
  const body = screen.getByRole("article");
  const named = within(body).getAllByRole("link", { name: "Cache uses Redis" });
  expect(named.map((link) => link.getAttribute("href"))).toEqual(named.map(() => "/memory/pages/redis"));
});

test("a page that does not exist offers the way back to the list", async () => {
  fakeMemory();
  open("/memory/pages/nope");
  const missing = (await screen.findByText(text.pages.notFound("nope"))).parentElement as HTMLElement;
  expect(within(missing).getByRole("link", { name: text.back }).getAttribute("href")).toBe("/memory/pages");
});

test("workstreams open with the first active one previewed beside the list while keeping the list address", async () => {
  fakeMemory();
  const router = open("/memory/workstreams");
  expect(await screen.findByText("Building the memory page.")).toBeTruthy();
  expect(router.state.location.pathname).toBe("/memory/workstreams");
});

test("pages open with the newest updated page previewed beside the list and show explicit updated dates", async () => {
  fakeMemory();
  const router = open("/memory/pages");
  expect(await screen.findByRole("heading", { name: "Cache uses Valkey" })).toBeTruthy();
  expect(router.state.location.pathname).toBe("/memory/pages");
  const list = screen.getByRole("navigation", { name: text.tabs.pages });
  expect(list.textContent).toContain("12 月 8 日 更新");

  // Filtering the list keeps the wide-screen default preview in sync with the first matching page.
  await userEvent.type(screen.getByRole("searchbox", { name: text.filter }), "crlf");
  expect(await screen.findByRole("heading", { name: "CRLF breaks hashes" })).toBeTruthy();
});

test("conversations are counted by month, open the newest month by default, and toggle cleanly", async () => {
  fakeMemory();
  const router = open("/memory/raw");
  expect(await screen.findByText(text.raw.lead(4))).toBeTruthy();
  const month = () => screen.getByRole("button", { name: new RegExp(text.raw.month(2026, 12)) });
  const december = month();
  expect(december.getAttribute("aria-expanded")).toBe("true");
  for (const count of [text.raw.sessions(3), "Claude Code2", "Oh My Pi1", "box 2", "laptop 1"]) {
    expect(december.textContent).toContain(count);
  }

  const sessions = await screen.findAllByRole("link", { name: /Fix the build|Add a page|没有用户发言/ });
  expect(sessions.map((link) => link.getAttribute("href"))).toEqual([
    "/memory/raw/box/omp/2026-12/b",
    "/memory/raw/box/claude/2026-12/a",
    "/memory/raw/laptop/claude/2026-12/c",
  ]);

  await userEvent.click(december);
  expect(router.state.location.search).toBe("?month=none");
  expect(december.getAttribute("aria-expanded")).toBe("false");

  await userEvent.click(december);
  expect(router.state.location.search).toBe("?month=2026-12");
  expect(december.getAttribute("aria-expanded")).toBe("true");

  await userEvent.click(screen.getByRole("radio", { name: "laptop" }));
  expect(month().textContent).toContain(text.raw.sessions(1));
  expect(month().textContent).not.toContain("box");
});

test("the way back from a conversation opened from a month returns to that month", async () => {
  const memory = fakeMemory();
  memory.transcripts.set("box/claude/2026-12/a", [JSON.stringify({ role: "user", text: "Fix the build" })]);
  const router = open("/memory/raw?month=2026-12");
  await userEvent.click(await screen.findByRole("link", { name: /Fix the build/ }));
  await screen.findByRole("heading", { name: "Fix the build" });
  // The session came from the list already read, so its month was not read again to name it.
  expect(memory.sentTo("GET", "/api/raw").filter((sent) => sent.query.has("month"))).toEqual([]);
  await userEvent.click(screen.getByRole("link", { name: text.reader.back }));
  await waitFor(() => expect(router.state.location.search).toBe("?month=2026-12"));
});

test("the reader opens a long conversation at the line asked for and reads on as it scrolls", async () => {
  const memory = fakeMemory();
  open("/memory/raw/box/claude/2026-11/s1?line=1500");
  expect(await screen.findByRole("heading", { name: "Why is the build failing?" })).toBeTruthy();
  await waitFor(() => expect(scrolledTo).toEqual(["line-1500"]));
  const asked = () => memory.sentTo("GET", "/api/raw/lines").map((sent) => sent.query.get("from"));
  expect(asked()).toContain("1494");
  expect(asked()).not.toContain("1594");

  // A run of tool calls is one folded line until opened; the one holding the lines asked for is open.
  const tools = screen.getAllByRole("button", { name: text.reader.tools(1) });
  expect(tools.filter((button) => button.getAttribute("aria-expanded") === "false").length).toBeGreaterThan(0);

  seen?.();
  await waitFor(() => expect(asked()).toContain("1594"));
  expect(screen.getByRole("button", { name: text.reader.earlier })).toBeTruthy();
});

test("a failed read stops the reader reading on by itself, and it reads on when asked", async () => {
  const memory = fakeMemory();
  let failing = true;
  memory.on.set("GET /api/raw/lines", (_, query) =>
    failing && query.get("from") === "101"
      ? { status: 503, body: { error: "Unavailable", message: "restarting" } }
      : undefined,
  );
  open("/memory/raw/box/claude/2026-11/s1");
  await screen.findByRole("heading", { name: "Why is the build failing?" });
  const asked = () => memory.sentTo("GET", "/api/raw/lines").filter((sent) => sent.query.get("from") === "101").length;

  seen?.();
  expect(await screen.findByText(copy.memory.loadFailed("restarting"))).toBeTruthy();
  expect(asked()).toBe(1);
  expect(seen).toBeNull();

  failing = false;
  await userEvent.click(screen.getByRole("button", { name: text.reader.more }));
  await waitFor(() => expect(asked()).toBe(2));
});

test("a link to other lines of the same conversation scrolls there", async () => {
  fakeMemory();
  const router = open("/memory/raw/box/claude/2026-11/s1?line=1500");
  await waitFor(() => expect(scrolledTo).toEqual(["line-1500"]));
  await router.navigate("/memory/raw/box/claude/2026-11/s1?line=40");
  await waitFor(() => expect(scrolledTo).toEqual(["line-1500", "line-40"]));
});

test("a conversation that is not there says so", async () => {
  fakeMemory();
  open("/memory/raw/box/claude/2026-11/gone");
  expect(await screen.findByText(text.reader.notFound)).toBeTruthy();
});

test("the reader skips meta header lines without reporting unreadable, scrolls #L1 to the first turn, and queries sessions without month", async () => {
  const memory = fakeMemory();
  memory.raw.push({
    id: "box/omp/2026-11/resumed",
    machine: "box",
    client: "omp",
    started: "2026-11-30T23:00:00",
    ended: "2026-12-02T10:00:00",
    entries: 3,
    title: "Refactor capture pipeline",
  });
  memory.transcripts.set("box/omp/2026-11/resumed", [
    JSON.stringify({
      ts: "2026-11-30T23:00:00Z",
      role: "meta",
      title: "Refactor capture pipeline",
      cwd: "~/projects/my-app",
    }),
    JSON.stringify({ ts: "2026-11-30T23:00:00Z", role: "user", text: "Let us split the format readers." }),
    JSON.stringify({ ts: "2026-12-02T10:00:00Z", role: "assistant", text: "Split into three files." }),
  ]);

  open("/memory/raw/box/omp/2026-11/resumed?line=1");
  expect(await screen.findByRole("heading", { name: "Refactor capture pipeline" })).toBeTruthy();
  expect(screen.getByText("Let us split the format readers.")).toBeTruthy();
  expect(screen.queryByText(text.reader.unreadable(1))).toBeNull();
  await waitFor(() => expect(scrolledTo).toEqual(["line-2"]));
  expect(memory.sentTo("GET", "/api/raw").every((sent) => !sent.query.has("month"))).toBe(true);
});

type PageHit = components["schemas"]["PageSearchHit"];
type RawHit = components["schemas"]["RawSearchHit"];

function pageHit(slug: string, probability: number, fields: Partial<PageHit> = {}): PageHit {
  return {
    slug,
    path: `pages/${slug}.md`,
    lineFrom: 7,
    lineTo: 12,
    title: slug,
    summary: `${slug} summary.`,
    updated: "2026-12-01",
    match: `${slug} matched excerpt.`,
    links: [],
    probability,
    ...fields,
  };
}

function rawHit(source: string, probability: number, fields: Partial<RawHit> = {}): RawHit {
  return {
    source,
    lineFrom: 2,
    lineTo: 4,
    date: "2026-12-01",
    project: "my-app",
    title: null,
    match: `${source} matched excerpt.`,
    probability,
    ...fields,
  };
}

test("search shows it is looking, then the results by confidence, drawn rather than numbered", async () => {
  const memory = fakeMemory();
  let release = () => {};
  memory.held.set("/api/pages/search", new Promise((resolve) => (release = () => resolve())));
  memory.pageSearch = () => ({
    items: [pageHit("low", 0.05), pageHit("high", 0.7)],
    totalMatches: 2,
    notes: [],
    text: "",
  });
  open("/memory/search?q=cache");

  expect(await screen.findByText(text.search.searching)).toBeTruthy();
  release();
  const results = await screen.findAllByRole("img", { name: /把握/ });
  expect(results.map((bar) => bar.getAttribute("aria-label"))).toEqual([
    `${text.search.confidence}：${text.search.confidenceLevel(0.7)}`,
    `${text.search.confidence}：${text.search.confidenceLevel(0.05)}`,
  ]);
  expect(screen.queryByText("0.7")).toBeNull();
  expect(screen.queryByText(/70%/)).toBeNull();
});

test("search says plainly when nothing was found, and what the service's notes mean", async () => {
  const memory = fakeMemory();
  memory.pageSearch = () => ({
    items: [],
    totalMatches: 0,
    notes: ["Note: full-text only (embedding model unavailable)."],
    text: "",
  });
  open("/memory/search?q=weather");
  expect(await screen.findByText(text.search.none)).toBeTruthy();
  expect(screen.getByText(text.search.notes["Note: full-text only (embedding model unavailable)."] ?? "")).toBeTruthy();
});

test("a result leads to where it was found: a page, or the lines of a conversation", async () => {
  const memory = fakeMemory();
  memory.pageSearch = () => ({
    items: [pageHit("cache", 0.7, { title: "Cache uses Valkey" })],
    totalMatches: 1,
    notes: [],
    text: "",
  });
  memory.rawSearch = () => ({
    items: [
      rawHit("box/omp/2026-12/s2", 0.5, { title: "Aurora shader calibration" }),
      rawHit("box/claude/2026-11/s1", 0.4, { lineFrom: 40, lineTo: 52, title: null }),
    ],
    totalMatches: 2,
    notes: [],
    text: "",
  });
  const router = open("/memory/search?q=cache");
  await userEvent.click(await screen.findByRole("link", { name: /Cache uses Valkey/ }));
  expect(router.state.location.pathname).toBe("/memory/pages/cache");

  await router.navigate("/memory/search?q=cache&scope=raw");
  expect(await screen.findByRole("link", { name: "Aurora shader calibration" })).toBeTruthy();
  await userEvent.click(await screen.findByRole("link", { name: text.search.rawTitle("Claude Code", "2026-11") }));
  expect(router.state.location.pathname + router.state.location.search).toBe(
    "/memory/raw/box/claude/2026-11/s1?line=40&to=52",
  );
});

test("the unranked note is told in plain words", async () => {
  const memory = fakeMemory();
  memory.pageSearch = () => ({
    items: [pageHit("cache", 0.7)],
    totalMatches: 1,
    notes: ["Note: unranked (decision model unavailable)."],
    text: "",
  });
  open("/memory/search?q=cache");
  expect(await screen.findByText(text.search.notes["Note: unranked (decision model unavailable)."] ?? "")).toBeTruthy();
});

test("search defaults to pages, falls back legacy scope=all to pages, and switches to raw", async () => {
  const memory = fakeMemory();
  const router = open("/memory/search?q=cache&scope=all");
  await screen.findByText(text.search.none);
  expect(memory.sentTo("POST", "/api/pages/search")).toHaveLength(1);

  await userEvent.click(screen.getByRole("radio", { name: text.search.scopes.raw }));
  await waitFor(() => expect(router.state.location.search).toContain("scope=raw"));
  await waitFor(() => expect(memory.sentTo("POST", "/api/raw/search")).toHaveLength(1));
});

test("a failed search says why", async () => {
  const memory = fakeMemory();
  memory.pageSearch = () => ({
    status: 503,
    body: { error: "ModelsNotConfigured", message: "models are not configured" },
  });
  open("/memory/search?q=cache");
  expect(await screen.findByText(text.search.failed("models are not configured"))).toBeTruthy();

  memory.pageSearch = () => ({ items: [], totalMatches: 0, notes: [], text: "" });
  await userEvent.click(screen.getByRole("button", { name: copy.memory.retry }));
  expect(await screen.findByText(text.search.none)).toBeTruthy();
});

test("searching toggles rummage mist until results arrive", async () => {
  resetPaperScene();
  const memory = fakeMemory();
  try {
    const gate = { resolve: () => {} };
    memory.held.set(
      "/api/pages/search",
      new Promise<void>((resolve) => {
        gate.resolve = resolve;
      }),
    );
    open("/memory/search?q=cache");
    await waitFor(() => expect(getPaperScene().rummaging).toBe(true));
    gate.resolve();
    await screen.findByText(text.search.none);
    expect(getPaperScene().rummaging).toBe(false);
  } finally {
    resetPaperScene();
  }
});
