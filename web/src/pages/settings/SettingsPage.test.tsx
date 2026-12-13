import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";
import { afterEach, expect, test, vi } from "vitest";
import { copy } from "../../copy";
import { PAPER_STORAGE_KEY, resetPaperPrefs } from "../../lib/paper-prefs";
import { type PaperEvent, subscribePaperWorld } from "../../lib/paper-world";
import { fakeService, type FakeService } from "./fake-service";
import { SettingsPage } from "./SettingsPage";
import { testDocument } from "./test-document";

const text = copy.settings;

afterEach(() => {
  vi.unstubAllGlobals();
});

function open(path = "/settings") {
  const queries = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createMemoryRouter(
    [
      { path: "/settings/*", element: <SettingsPage /> },
      { path: "/", element: <p>home</p> },
    ],
    { initialEntries: [path] },
  );
  render(
    <QueryClientProvider client={queries}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return router;
}

async function loaded() {
  await screen.findByRole("heading", { name: text.models.roles.embedding });
}

function saveNote() {
  return screen.getByRole("region", { name: text.save.note });
}

function sentChanges(service: FakeService) {
  return service.sentTo("PUT", "/api/settings").map((sent) => (sent.body as { changes: unknown }).changes);
}

test("each part of the page has its own address, and the browser goes back between them", async () => {
  fakeService();
  const router = open("/settings/logs");

  expect(await screen.findByText(text.logs.lead)).toBeTruthy();
  await userEvent.click(screen.getByRole("link", { name: text.tabs.about }));
  expect(router.state.location.pathname).toBe("/settings/about");
  expect(await screen.findByText(text.about.files)).toBeTruthy();

  await router.navigate(-1);
  expect(await screen.findByText(text.logs.lead)).toBeTruthy();
  await userEvent.click(screen.getByRole("link", { name: text.tabs.config }));
  await loaded();
});

test("a model not configured says so, on its card and above both", async () => {
  fakeService();
  open();
  await loaded();

  expect(screen.getByText(text.models.missing)).toBeTruthy();
  expect(screen.getAllByRole("button", { name: text.models.notConfigured })).toHaveLength(1);
  expect(screen.getAllByRole("button", { name: text.models.configured })).toHaveLength(1);

  // Models keep PaperCard containers without decorative tape; routine form sections sit directly on the paper.
  const modelCard = screen.getByRole("heading", { level: 3, name: text.models.roles.embedding }).closest(".pen-card");
  expect(modelCard).not.toBeNull();
  expect(modelCard?.querySelector(".pen-card-fasten")).toBeNull();
  expect(screen.getByRole("textbox", { name: text.host.description }).closest(".pen-card")).toBeNull();
  expect(screen.getByRole("switch", { name: text.capture.pull }).closest(".pen-card")).toBeNull();
});

test("changes are counted in a note at the foot of the page, and dropped all at once", async () => {
  fakeService();
  open();
  await loaded();
  expect(screen.queryByRole("region", { name: text.save.note })).toBeNull();

  await userEvent.type(screen.getByRole("textbox", { name: text.host.description }), "Main box");
  await userEvent.click(screen.getByRole("switch", { name: text.capture.pull }));
  expect(within(saveNote()).getByText(text.save.changes(2))).toBeTruthy();

  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.discard }));
  await waitFor(() => expect(screen.queryByRole("region", { name: text.save.note })).toBeNull());
  expect((screen.getByRole("textbox", { name: text.host.description }) as HTMLInputElement).value).toBe("");
  expect(screen.getByRole("switch", { name: text.capture.pull }).getAttribute("aria-checked")).toBe("true");
});

test("a save sends only what changed, then the page waits for a restart", async () => {
  const service = fakeService();
  open();
  await loaded();

  await userEvent.click(screen.getByRole("button", { name: text.advanced.heading }));
  for (let i = 0; i < 3; i++) {
    await userEvent.click(screen.getByRole("button", { name: text.advanced.more }));
  }
  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));

  expect(sentChanges(service)).toEqual([{ topK: 8 }]);
  expect(service.sentTo("PUT", "/api/settings")[0]?.body).toMatchObject({ hash: "hash-1" });
  expect(await screen.findByText(text.restart.pending)).toBeTruthy();
  await waitFor(() => expect(screen.queryByRole("region", { name: text.save.note })).toBeNull());
});

test("settings changed in config.yaml by hand wait for a restart too", async () => {
  const service = fakeService();
  service.status = { ...service.status, restartNeeded: true };
  open();

  expect(await screen.findByText(text.restart.pending)).toBeTruthy();
});

test("a restart is followed until the service is back", async () => {
  const service = fakeService();
  service.status = { ...service.status, restartNeeded: true };
  open();

  await userEvent.click(await screen.findByRole("button", { name: text.restart.now }));
  expect(await screen.findByText(text.restart.restarting)).toBeTruthy();
  expect(service.sentTo("POST", "/api/restart")).toHaveLength(1);

  service.status = { ...service.status, restartNeeded: false };
  expect(await screen.findByText(text.restart.done, {}, { timeout: 3000 })).toBeTruthy();
  expect(screen.queryByText(text.restart.restarting)).toBeNull();
  expect(screen.queryByText(text.restart.pending)).toBeNull();
});

test("a restart that kept the old settings says why and offers another try", async () => {
  const service = fakeService();
  service.status = { ...service.status, restartNeeded: true };
  open();

  await userEvent.click(await screen.findByRole("button", { name: text.restart.now }));
  service.status = {
    ...service.status,
    restartProblem: "The restart kept the running settings: port 18888 is in use.",
  };

  expect(await screen.findByText(text.restart.failed, {}, { timeout: 3000 })).toBeTruthy();
  expect(
    screen.getByText(text.serviceSaid("The restart kept the running settings: port 18888 is in use.")),
  ).toBeTruthy();
  expect(screen.getByRole("button", { name: text.restart.again })).toBeTruthy();
});

test("a save made on an old read of config.yaml is refused, and the page keeps the changes to save again", async () => {
  const service = fakeService();
  service.on.set("PUT /api/settings", () => ({
    status: 409,
    body: {
      error: "ConfigChanged",
      message: "config.yaml changed since it was read; read it again and redo the change.",
    },
  }));
  open();
  await loaded();

  const description = screen.getByRole("textbox", { name: text.host.description });
  await userEvent.type(description, "Main box");
  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));
  expect(await screen.findByText(text.save.changedElsewhere)).toBeTruthy();

  // Meanwhile topK was changed elsewhere: reading again takes that in rather than saving the old value back.
  service.settings = testDocument({ hash: "hash-3", topK: { value: 8, default: 5, source: "file", editable: true } });
  service.on.delete("PUT /api/settings");
  await userEvent.click(screen.getByRole("button", { name: text.save.reload }));
  await waitFor(() => expect(screen.queryByText(text.save.changedElsewhere)).toBeNull());
  expect((description as HTMLInputElement).value).toBe("Main box");

  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));
  await waitFor(() => expect(service.sentTo("PUT", "/api/settings")).toHaveLength(2));
  expect(service.sentTo("PUT", "/api/settings")[1]?.body).toEqual({
    hash: "hash-3",
    changes: { description: "Main box" },
  });
});

test("a problem the service finds is shown under the field it names", async () => {
  const service = fakeService();
  service.on.set("PUT /api/settings", () => ({
    status: 400,
    body: {
      error: "ConfigInvalid",
      message:
        '/home/me/.tacit/config.yaml has problems:\n- clients[1].contextFile: "~/x" is not a file this machine can write.',
    },
  }));
  open();
  await loaded();

  await userEvent.type(screen.getByRole("textbox", { name: text.host.description }), "x");
  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));

  const field = await screen.findByDisplayValue("~/.codex/AGENTS.md");
  expect(field.getAttribute("aria-invalid")).toBe("true");
  expect(screen.getByText(text.serviceSaid('"~/x" is not a file this machine can write.'))).toBeTruthy();
});

test("what the page can tell is wrong is marked at once, and nothing is saved until it is fixed", async () => {
  fakeService();
  open();
  await loaded();

  const minutes = screen.getByRole("textbox", { name: text.capture.minutesOf(text.capture.idle) });
  await userEvent.clear(minutes);
  await userEvent.type(minutes, "0");

  expect(screen.getByText(text.problems.range(1, 1440))).toBeTruthy();
  expect(within(saveNote()).getByText(text.save.fixFirst)).toBeTruthy();
  expect((within(saveNote()).getByRole("button", { name: text.save.save }) as HTMLButtonElement).disabled).toBe(true);
});

test("a key is never shown: set, it can be cleared; from the environment, it cannot be touched", async () => {
  const service = fakeService();
  service.settings = testDocument({
    decision: {
      url: "https://models.example/v1/systemone",
      model: "jev",
      provider: "generic",
      apiKey: { source: "environment", variable: "TACIT_DECISION_API_KEY" },
    },
  });
  open();
  await loaded();

  expect(screen.getByText(text.models.keySet)).toBeTruthy();
  expect(screen.getByText("TACIT_DECISION_API_KEY")).toBeTruthy();
  expect(screen.getAllByRole("button", { name: text.models.replaceKey })).toHaveLength(1);

  await userEvent.click(screen.getByRole("button", { name: text.models.replaceKey }));
  await userEvent.click(screen.getByRole("button", { name: text.models.clearKey }));
  expect(screen.getByText(text.models.keyCleared)).toBeTruthy();
  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));

  expect(sentChanges(service)).toEqual([{ embedding: { clearApiKey: true } }]);
});

test("a model is tried as typed, before it is saved", async () => {
  const service = fakeService();
  service.on.set("POST /api/probe", (body) => ({
    status: 200,
    body: {
      results: [
        {
          role: (body as { role: string }).role,
          outcome: "failed",
          failure: "network",
          statusCode: null,
          responseBody: null,
          elapsedMilliseconds: 3,
        },
      ],
    },
  }));
  open();
  await loaded();

  const decision = screen.getByRole("heading", { name: text.models.roles.decision }).closest("section")!;
  await userEvent.type(
    within(decision).getByRole("textbox", { name: text.models.url }),
    "http://127.0.0.1:9/v1/systemone",
  );
  await userEvent.type(within(decision).getByRole("textbox", { name: text.models.model }), "jev");
  await userEvent.click(within(decision).getByRole("button", { name: text.models.test }));

  expect(await within(decision).findByText(text.models.failures.network)).toBeTruthy();
  expect(service.sentTo("POST", "/api/probe")[0]?.body).toEqual({
    role: "decision",
    url: "http://127.0.0.1:9/v1/systemone",
    model: "jev",
    provider: "generic",
    apiKey: null,
    clearApiKey: false,
  });
  expect(service.sentTo("PUT", "/api/settings")).toHaveLength(0);

  service.on.delete("POST /api/probe");
  await userEvent.click(within(decision).getByRole("button", { name: text.models.test }));
  expect(await within(decision).findByText(text.models.passed(42))).toBeTruthy();
});

test("a client is added from a preset, or filled in by hand with a multiline capture command", async () => {
  const service = fakeService();
  open();
  await loaded();

  await userEvent.click(screen.getByRole("button", { name: text.clients.add }));
  expect(
    (screen.getByRole("button", { name: text.clients.presetAdded("Claude Code") }) as HTMLButtonElement).disabled,
  ).toBe(true);
  expect(screen.getByRole("button", { name: text.clients.custom })).toBeTruthy();
  await userEvent.click(screen.getByRole("button", { name: "Oh My Pi" }));

  const omp = (await screen.findByRole("heading", { name: "Oh My Pi" })).closest("li")!;
  expect(within(omp).getByText(text.clients.afterSave)).toBeTruthy();
  await userEvent.click(within(omp).getByRole("button", { name: text.more }));
  await userEvent.click(screen.getByRole("menuitem", { name: text.clients.edit }));
  expect(within(omp).queryByRole("textbox", { name: text.clients.name })).toBeNull();
  expect(within(omp).getByRole("textbox", { name: text.clients.contextFile })).toBeTruthy();

  await userEvent.click(screen.getByRole("button", { name: text.clients.add }));
  await userEvent.click(screen.getByRole("button", { name: text.clients.custom }));
  const custom = screen.getByRole("heading", { name: text.clients.custom }).closest("li")!;
  await userEvent.type(within(custom).getByRole("textbox", { name: text.clients.name }), "mine");
  await userEvent.type(within(custom).getByRole("textbox", { name: text.clients.contextFile }), "~/mine.md");
  await userEvent.type(within(custom).getByRole("textbox", { name: text.clients.sessionsDir }), "~/mine/sessions");
  await userEvent.type(
    within(custom).getByRole("textbox", { name: text.clients.capture }),
    "python3{enter}~/scripts/mine.py",
  );

  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));
  expect(sentChanges(service)).toEqual([
    {
      clients: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          sessionsDir: "~/.claude/projects",
          capture: ["python3", "~/.tacit/plugins/claude.py"],
        },
        { name: "codex", contextFile: "~/.codex/AGENTS.md", sessionsDir: null, capture: null },
        {
          name: "omp",
          contextFile: "/home/me/.omp/agent/AGENTS.md",
          sessionsDir: "/home/me/.omp/agent/sessions",
          capture: null,
        },
        {
          name: "mine",
          contextFile: "~/mine.md",
          sessionsDir: "~/mine/sessions",
          capture: ["python3", "~/scripts/mine.py"],
        },
      ],
    },
  ]);
});

test("a client's marks tell whether its block is written and its sessions kept, and a removed one leaves on save", async () => {
  const service = fakeService();
  open();
  await loaded();

  const claude = screen.getByRole("heading", { name: "Claude Code" }).closest("li")!;
  const codex = screen.getByRole("heading", { name: "Codex" }).closest("li")!;
  expect(within(claude).getByRole("button", { name: text.clients.blockWritten })).toBeTruthy();
  expect(within(claude).getByRole("button", { name: text.clients.archiving })).toBeTruthy();
  expect(within(codex).getByRole("button", { name: text.clients.blockMissing })).toBeTruthy();
  expect(within(codex).getByRole("button", { name: text.clients.notArchived })).toBeTruthy();

  await userEvent.click(within(codex).getByRole("button", { name: text.more }));
  await userEvent.click(screen.getByRole("menuitem", { name: text.clients.remove }));
  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));

  expect(sentChanges(service)).toEqual([
    {
      clients: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          sessionsDir: "~/.claude/projects",
          capture: ["python3", "~/.tacit/plugins/claude.py"],
        },
      ],
    },
  ]);
});

test("a timer switched off saves as 0, and switched back on runs as often as before", async () => {
  const service = fakeService();
  open();
  await loaded();

  const scan = screen.getByRole("switch", { name: text.capture.scan });
  await userEvent.click(scan);
  expect(screen.getByText(text.capture.off)).toBeTruthy();
  await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));
  expect(sentChanges(service)).toEqual([{ scanMinutes: 0 }]);

  await userEvent.click(screen.getByRole("switch", { name: text.capture.scan }));
  expect(
    (screen.getByRole("textbox", { name: text.capture.minutesOf(text.capture.scan) }) as HTMLInputElement).value,
  ).toBe("15");
});

test("the log shows only warnings and errors, newest first by day, and counts today's on its tab", async () => {
  const service = fakeService();
  service.logs = {
    today: "2026-12-09",
    days: [
      {
        date: "2026-12-09",
        today: "2026-12-09",
        next: 3,
        entries: [
          { time: "2026-12-09T08:00:00+08:00", level: "information", message: "Listening." },
          { time: "2026-12-09T08:15:00+08:00", level: "warning", message: "The decision model did not answer." },
          { time: "2026-12-09T09:42:00+08:00", level: "error", message: "The pull failed." },
        ],
      },
      {
        date: "2026-12-06",
        today: "2026-12-09",
        next: 1,
        entries: [{ time: "2026-12-06T22:03:00+08:00", level: "information", message: "Pulled." }],
      },
    ],
  };
  open("/settings/logs");

  const today = await screen.findByRole("region", { name: text.logs.today });
  const lines = within(today)
    .getAllByRole("listitem")
    .map((line) => line.textContent);
  expect(lines).toHaveLength(2);
  expect(lines[0]).toContain("The pull failed.");
  expect(lines[1]).toContain("The decision model did not answer.");
  expect(screen.queryByText("Listening.")).toBeNull();
  expect(screen.queryByRole("region", { name: text.logs.day(new Date(2026, 11, 6)) })).toBeNull();
  expect(screen.getByText(text.warningsToday(2))).toBeTruthy();
  expect(within(today).getByRole("button", { name: text.logs.levels.error })).toBeTruthy();

  await userEvent.click(screen.getByRole("radio", { name: text.logs.filters.error }));
  expect(within(today).getAllByRole("listitem")).toHaveLength(1);
  expect(within(today).getByText("The pull failed.")).toBeTruthy();
  expect(within(today).queryByText("The decision model did not answer.")).toBeNull();
});

test("filtering logs to errors only shows an empty note when only warnings exist, and keeps URLs intact", async () => {
  const service = fakeService();
  service.logs = {
    today: "2026-12-09",
    days: [
      {
        date: "2026-12-09",
        today: "2026-12-09",
        next: 2,
        entries: [
          {
            time: "2026-12-09T08:15:00+08:00",
            level: "warning",
            message: "Skipped record in /tmp/a.jsonl from https://api.example.com/v1/embeddings.",
          },
        ],
      },
    ],
  };
  open("/settings/logs");

  const code = await screen.findByText("/tmp/a.jsonl");
  expect(code.tagName).toBe("CODE");
  expect(screen.getByText(/https:\/\/api\.example\.com\/v1\/embeddings\./)).toBeTruthy();
  await userEvent.click(screen.getByRole("radio", { name: text.logs.filters.error }));
  expect(await screen.findByText(text.logs.noErrors)).toBeTruthy();
});

test("a quiet log says so, with no count on its tab", async () => {
  fakeService();
  open("/settings/logs");

  expect(await screen.findByText(text.logs.quiet)).toBeTruthy();
  expect(screen.queryByText(text.warningsToday(0))).toBeNull();
});

test("about shows the version, checks for a newer one, and copies where the files are", async () => {
  const service = fakeService();
  service.latest = "2.1.0";
  // The clipboard API only exists in a secure context, which a page served from localhost is.
  vi.stubGlobal("isSecureContext", true);
  const user = userEvent.setup();
  open("/settings/about");

  expect(await screen.findByText("2.0.0")).toBeTruthy();
  await user.click(screen.getByRole("button", { name: text.about.check }));
  expect(await screen.findByText(text.about.newer("2.1.0"))).toBeTruthy();
  expect(service.sentTo("GET", "/api/update-check")).not.toHaveLength(0);

  await user.click(await screen.findByRole("button", { name: text.about.copy(text.about.config) }));
  expect(await navigator.clipboard.readText()).toBe("/home/me/.tacit/config.yaml");
  expect(await screen.findByRole("button", { name: text.about.copied })).toBeTruthy();
});

test("what only config.yaml can change is shown locked", async () => {
  fakeService();
  open();
  await loaded();

  for (const label of [text.host.machine, text.host.port, text.paths.memory, text.paths.raw]) {
    expect(screen.getByRole("button", { name: label }).getAttribute("aria-describedby")).toBeTruthy();
  }
  expect(screen.queryByRole("textbox", { name: text.host.machine })).toBeNull();
  expect(screen.queryByRole("textbox", { name: text.host.port })).toBeNull();
});

test("a menu opens from its button, moves with the arrow keys, and Escape hands focus back", async () => {
  fakeService();
  open();
  await loaded();

  const claude = screen.getByRole("heading", { name: "Claude Code" }).closest("li")!;
  const more = within(claude).getByRole("button", { name: text.more });
  await userEvent.click(more);
  const menu = screen.getAllByRole("menu").find((item) => item.matches(":popover-open"))!;
  expect(document.activeElement).toBe(within(menu).getByRole("menuitem", { name: text.clients.edit }));

  await userEvent.keyboard("{ArrowDown}");
  expect(document.activeElement).toBe(within(menu).getByRole("menuitem", { name: text.clients.remove }));
  await userEvent.keyboard("{Escape}");
  expect(menu.matches(":popover-open")).toBe(false);
  await waitFor(() => expect(document.activeElement).toBe(more));
});

test("a tip shows while its mark is focused and goes on Escape", async () => {
  fakeService();
  open();
  await loaded();

  const mark = screen.getAllByRole("button", { name: text.clients.heading })[0]!;
  await userEvent.tab();
  mark.focus();
  const tip = document.getElementById(mark.getAttribute("aria-describedby")!)!;
  expect(tip.textContent).toBe(text.clients.about);
  expect(tip.matches(":popover-open")).toBe(true);

  await userEvent.keyboard("{Escape}");
  expect(tip.matches(":popover-open")).toBe(false);
});

test("leaving the settings with unsaved changes asks first, in a dialog that stays by default", async () => {
  fakeService();
  const router = open();
  await loaded();
  await userEvent.type(screen.getByRole("textbox", { name: text.host.description }), "x");

  void router.navigate("/");
  const dialog = await screen.findByRole("dialog", { name: text.save.leaveTitle });
  expect(within(dialog).getByText(text.save.leave(1))).toBeTruthy();
  expect(document.activeElement).toBe(within(dialog).getByRole("button", { name: text.save.stay }));
  await userEvent.click(within(dialog).getByRole("button", { name: text.save.stay }));
  await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  expect(router.state.location.pathname).toBe("/settings");

  // Closed without an answer, as Escape does, the dialog stays.
  void router.navigate("/");
  const dismissed = await screen.findByRole("dialog", { name: text.save.leaveTitle });
  if (!(dismissed instanceof HTMLDialogElement)) {
    throw new Error("the leave prompt is not a dialog element");
  }
  dismissed.close();
  await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  expect(router.state.location.pathname).toBe("/settings");

  void router.navigate("/");
  const again = await screen.findByRole("dialog", { name: text.save.leaveTitle });
  await userEvent.click(within(again).getByRole("button", { name: text.save.leaveAnyway }));
  expect(await screen.findByText("home")).toBeTruthy();
});

test("the decision model's examples follow the protocol, and Cloudflare asks to check the threshold", async () => {
  fakeService();
  open();
  await loaded();
  const card = screen.getByRole("heading", { name: text.models.roles.decision }).closest("section");
  if (card === null) {
    throw new Error("the decision model has no card");
  }
  const url = within(card).getByRole("textbox", { name: text.models.url });
  const model = within(card).getByRole("textbox", { name: text.models.model });
  expect(url.getAttribute("placeholder")).toBe(text.models.urlHint.generic);
  expect(model.getAttribute("placeholder")).toBe(text.models.modelHint.generic);
  expect(within(card).queryByText(text.models.thresholdCheck)).toBeNull();

  await userEvent.click(within(card).getByRole("radio", { name: text.models.providers.cloudflare }));
  expect(url.getAttribute("placeholder")).toBe(text.models.urlHint.cloudflare);
  expect(model.getAttribute("placeholder")).toBe(text.models.modelHint.cloudflare);
  expect(within(card).getByText(text.models.thresholdCheck)).toBeTruthy();
});

test("the abstain threshold says where its default comes from and marks it on the slider", async () => {
  fakeService();
  open();
  await loaded();
  await userEvent.click(screen.getByRole("button", { name: text.advanced.heading }));
  expect(await screen.findByText(text.advanced.abstainCalibrated("0.80"))).toBeTruthy();
  expect(screen.getByText(text.advanced.abstainDefault)).toBeTruthy();
});

test("appearance settings save locally to localStorage immediately without dirtying config or calling the server", async () => {
  resetPaperPrefs();
  const service = fakeService();
  open("/settings/appearance");

  const rich = await screen.findByRole("radio", { name: text.appearance.presets.rich });
  expect(screen.getByRole("radio", { name: text.appearance.presets.light }).getAttribute("aria-checked")).toBe("true");
  await userEvent.click(rich);
  expect(rich.getAttribute("aria-checked")).toBe("true");

  const inkSwitch = screen.getByRole("switch", { name: text.appearance.inkLabel });
  await userEvent.click(inkSwitch);
  expect(inkSwitch.getAttribute("aria-checked")).toBe("false");
  expect(screen.getByText(text.appearance.customNote)).toBeTruthy();

  await userEvent.click(screen.getByRole("radio", { name: text.appearance.dotStyles.repel }));
  expect(window.localStorage.getItem(PAPER_STORAGE_KEY)).toContain('"dotStyle":"repel"');
  expect(screen.queryByRole("region", { name: text.save.note })).toBeNull();
  expect(service.sentTo("PUT", "/api/settings")).toEqual([]);

  // Re-mounting reads back the persisted preferences from localStorage.
  cleanup();
  open("/settings/appearance");
  expect(
    (await screen.findByRole("radio", { name: text.appearance.dotStyles.repel })).getAttribute("aria-checked"),
  ).toBe("true");
  expect(screen.getByRole("switch", { name: text.appearance.inkLabel }).getAttribute("aria-checked")).toBe("false");

  await userEvent.click(screen.getByRole("button", { name: text.appearance.reset }));
  expect(screen.getByRole("radio", { name: text.appearance.presets.light }).getAttribute("aria-checked")).toBe("true");

  // Even when localStorage rejects writes (private mode / quota), toggling keeps working in memory.
  const setItem = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
    throw new DOMException("Quota exceeded", "QuotaExceededError");
  });
  try {
    const off = screen.getByRole("radio", { name: text.appearance.presets.off });
    await userEvent.click(off);
    expect(off.getAttribute("aria-checked")).toBe("true");
  } finally {
    setItem.mockRestore();
    resetPaperPrefs();
  }
});

test("saving config emits a forest ink drop event on the paper world", async () => {
  const service = fakeService();
  const events: PaperEvent[] = [];
  const off = subscribePaperWorld((event) => events.push(event));
  try {
    open();
    await loaded();
    await userEvent.click(screen.getByRole("switch", { name: text.capture.scan }));
    await userEvent.click(within(saveNote()).getByRole("button", { name: text.save.save }));
    await waitFor(() => expect(service.sentTo("PUT", "/api/settings")).toHaveLength(1));
    expect(events.some((event) => event.type === "ink" && event.kind === "forest")).toBe(true);
  } finally {
    off();
  }
});
