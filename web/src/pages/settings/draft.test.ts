import { expect, test } from "vitest";
import {
  changeCount,
  changesOf,
  formOf,
  isHostName,
  newClient,
  problemsOf,
  rebase,
  serverProblems,
  type SettingsForm,
} from "./draft";
import { testDocument } from "./test-document";

const document = testDocument();
const saved = formOf(document);

function edit(change: Partial<SettingsForm>): SettingsForm {
  return { ...saved, ...change };
}

test("an untouched form changes nothing", () => {
  expect(changesOf(document, saved)).toEqual({});
  expect(problemsOf(saved)).toEqual({});
});

test("only what was changed goes into the save", () => {
  const changes = changesOf(document, edit({ topK: 8, scanMinutes: "0", description: "  Main box " }));

  expect(changes).toEqual({ topK: 8, scanMinutes: 0, description: "Main box" });
  expect(changeCount(changes)).toBe(3);
});

test("a typed value back at what config.yaml holds is no change", () => {
  expect(changesOf(document, edit({ idleMinutes: "05", description: "" }))).toEqual({});
});

test("a model's fields are changed one by one, and its key only when one is typed or cleared", () => {
  const embedding = { ...saved.embedding, model: "bge-large", key: { kind: "replace", value: " new-key " } } as const;
  const decision = {
    url: "https://models.example/v1/systemone",
    model: "jev",
    provider: "cloudflare",
    key: { kind: "keep" },
  } as const;

  const changes = changesOf(document, edit({ embedding, decision }));

  expect(changes).toEqual({
    embedding: { model: "bge-large", apiKey: "new-key" },
    decision: { url: "https://models.example/v1/systemone", model: "jev", provider: "cloudflare" },
  });
  expect(changeCount(changes)).toBe(5);
  expect(changesOf(document, edit({ embedding: { ...saved.embedding, key: { kind: "clear" } } }))).toEqual({
    embedding: { clearApiKey: true },
  });
  expect(
    changesOf(document, edit({ embedding: { ...saved.embedding, key: { kind: "replace", value: " " } } })),
  ).toEqual({});
});

test("emptying a configured model takes it out of config.yaml", () => {
  const changes = changesOf(document, edit({ embedding: { ...saved.embedding, url: "", model: " " } }));

  expect(changes).toEqual({ embedding: { remove: true } });
  expect(changeCount(changes)).toBe(1);
});

test("clients are sent whole, with empty paths and blank capture lines normalized to null", () => {
  const clients = [
    saved.clients[0]!,
    newClient(document.presets[3]),
    { ...newClient(), name: "mine", contextFile: "~/m.md", capture: "  uv \n\n run \n ~/scripts/mine.py  " },
  ];

  expect(changesOf(document, edit({ clients }))).toEqual({
    clients: [
      {
        name: "claude",
        contextFile: "~/.claude/CLAUDE.md",
        sessionsDir: "~/.claude/projects",
        capture: ["python3", "~/.tacit/plugins/claude.py"],
      },
      { name: "hermes", contextFile: "/home/me/.hermes/SOUL.md", sessionsDir: null, capture: null },
      { name: "mine", contextFile: "~/m.md", sessionsDir: null, capture: ["uv", "run", "~/scripts/mine.py"] },
    ],
  });
});

test("the page finds missing, out-of-range and clashing fields itself", () => {
  const problems = problemsOf(
    edit({
      scanMinutes: "",
      idleMinutes: "0",
      pullMinutes: "1441",
      decision: { url: "models.example", model: "", provider: "generic", key: { kind: "keep" } },
      clients: [
        ...saved.clients,
        { id: "a", nameFixed: false, name: "claude", contextFile: "~/.CLAUDE/claude.md", sessionsDir: "", capture: "" },
        { id: "b", nameFixed: false, name: "My Tool", contextFile: "", sessionsDir: "~/sessions", capture: "" },
      ],
    }),
  );

  expect(problems).toEqual({
    scanMinutes: { kind: "range", min: 0, max: 1440 },
    idleMinutes: { kind: "range", min: 1, max: 1440 },
    pullMinutes: { kind: "range", min: 0, max: 1440 },
    "decision.url": { kind: "url" },
    "decision.model": { kind: "required" },
    "clients[2].name": { kind: "duplicateName" },
    "clients[2].contextFile": { kind: "sharedFile" },
    "clients[3].name": { kind: "clientName" },
    "clients[3].contextFile": { kind: "required" },
  });
});

test("the service's problems land on the fields their paths name, including capture elements", () => {
  const message = [
    "/home/me/.tacit/config.yaml has problems:",
    "- clients[2].capture[1]: Must be a non-empty command argument.",
    '- models.decision.url: "ftp://x" is not an http or https URL.',
    '- server.allowedHosts[1]: "a b" is not a hostname without a scheme or port.',
    "- clients: Client omp is listed more than once.",
    "- server.port: Must be 1-65535.",
  ].join("\n");

  expect(serverProblems(message)).toEqual({
    fields: {
      "clients[2].capture": { kind: "server", message: "Must be a non-empty command argument." },
      "decision.url": { kind: "server", message: '"ftp://x" is not an http or https URL.' },
      allowedHosts: { kind: "server", message: '"a b" is not a hostname without a scheme or port.' },
      clients: { kind: "server", message: "Client omp is listed more than once." },
    },
    other: ["server.port: Must be 1-65535."],
  });
  expect(serverProblems("The request body's changes.port is not valid.")).toEqual({
    fields: {},
    other: ["The request body's changes.port is not valid."],
  });
});

test("an allowed host is a bare name, without a scheme, a port or a path", () => {
  expect(["nas", "nas.example.net", "my-box.local"].map(isHostName)).toEqual([true, true, true]);
  expect(["http://nas", "nas:8080", "nas/x", "a b", "-nas", ""].map(isHostName)).toEqual([
    false,
    false,
    false,
    false,
    false,
    false,
  ]);
});

test("edits carried onto a newer read keep what they changed and take in what changed elsewhere", () => {
  const claude = saved.clients[0]!;
  const edited = edit({
    description: "Main box",
    allowedHosts: ["mine.example"],
    clients: [{ ...claude, sessionsDir: "~/elsewhere" }, newClient()],
    embedding: { ...saved.embedding, key: { kind: "clear" } },
  });
  const latest = testDocument({
    hash: "hash-2",
    topK: { value: 8, default: 5, source: "file", editable: true },
    allowedHosts: { value: ["theirs.example"], default: [], source: "file", editable: true },
    clients: {
      value: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          sessionsDir: "~/.claude/projects",
          capture: ["python3", "~/.tacit/plugins/claude.py"],
        },
        { name: "omp", contextFile: "~/.omp/agent/AGENTS.md", sessionsDir: null, capture: null },
      ],
      default: [],
      source: "file",
      editable: true,
    },
  });

  const form = rebase(document, edited, latest);

  expect(form.description).toBe("Main box");
  expect(form.topK).toBe(8);
  expect(form.allowedHosts).toEqual(["theirs.example", "mine.example"]);
  // claude keeps its edit, codex was removed elsewhere, omp was added elsewhere, the new one stays.
  expect(form.clients.map((client) => [client.name, client.sessionsDir])).toEqual([
    ["claude", "~/elsewhere"],
    ["omp", ""],
    ["", ""],
  ]);
  expect(form.embedding.key).toEqual({ kind: "clear" });
  expect(changesOf(latest, form).topK).toBeUndefined();
});

test("carried onto the same read, edits are as they were", () => {
  const edited = edit({ description: "Main box", topK: 7 });
  expect(rebase(document, edited, document)).toEqual(edited);
});
