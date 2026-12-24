import { describe, expect, it } from "bun:test";
import {
  changeCount,
  changesOf,
  formOf,
  isHostName,
  newClient,
  parseCapture,
  problemsOf,
  rebaseForm,
  serverProblems,
  type SettingsDocument,
} from "./draft";

function setting<T>(value: T, def: T = value, source: "default" | "file" = "default", editable = true) {
  return { value, default: def, source, editable };
}

function sampleDocument(overrides: Partial<SettingsDocument> = {}): SettingsDocument {
  return {
    hash: "h1",
    restartNeeded: false,
    machineName: setting("workstation", "workstation", "file", false),
    description: setting("Dev box", null as string | null, "file"),
    port: setting(18888, 18888, "default", false),
    allowedHosts: setting(["dev-box.local"], [] as string[], "file"),
    contextPath: setting("/home/user/.tacit/context", "/home/user/.tacit/context", "default", false),
    rawPath: setting("/home/user/.tacit/raw", "/home/user/.tacit/raw", "default", false),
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
    ...overrides,
  };
}

describe("settings draft helpers", () => {
  it("computes minimal changes and change counts", () => {
    const doc = sampleDocument();
    const form = formOf(doc);
    expect(changesOf(doc, form)).toEqual({});
    expect(changeCount(changesOf(doc, form))).toBe(0);

    const edited = {
      ...form,
      description: "Main workstation",
      topK: "8",
      abstainThreshold: "0.75",
      decision: { ...form.decision, model: "jev-v2", key: { kind: "clear" as const } },
    };
    const diff = changesOf(doc, edited);
    expect(diff).toEqual({
      description: "Main workstation",
      topK: 8,
      abstainThreshold: 0.75,
      decision: { model: "jev-v2", clearApiKey: true },
    });
    expect(changeCount(diff)).toBe(5);
  });

  it("rebases user edits onto a newer document without losing edits", () => {
    const base = sampleDocument();
    const edited = { ...formOf(base), description: "My new desc" };
    const latest = sampleDocument({
      hash: "h2",
      topK: setting(9, 5, "file"),
      description: setting("Old remote", null as string | null, "file"),
    });

    const merged = rebaseForm(base, edited, latest);
    expect(merged.description).toBe("My new desc");
    expect(merged.topK).toBe("9");
  });

  it("validates ranges, urls, duplicate client names and shared context files", () => {
    const doc = sampleDocument();
    const bad = {
      ...formOf(doc),
      pullMinutes: "-1",
      topK: "99",
      abstainThreshold: "1.5",
      embedding: { ...formOf(doc).embedding, url: "ftp://bad", model: "" },
      clients: [...formOf(doc).clients, { ...newClient(), name: "claude", contextFile: "~/.claude/CLAUDE.md" }],
    };
    const probs = problemsOf(bad);
    expect(probs.pullMinutes?.kind).toBe("range");
    expect(probs.topK?.kind).toBe("range");
    expect(probs.abstainThreshold?.kind).toBe("decimalRange");
    expect(probs["embedding.url"]?.kind).toBe("url");
    expect(probs["embedding.model"]?.kind).toBe("required");
    expect(probs["clients[1].name"]?.kind).toBe("duplicateName");
    expect(probs["clients[1].contextFile"]?.kind).toBe("sharedFile");
  });

  it("maps server error lines back to form field paths", () => {
    const mapped = serverProblems(
      "- models.embedding.url: Bad endpoint\n- clients[0].capture[0]: Missing executable\n- General problem",
    );
    expect(mapped.fields["embedding.url"]).toEqual({ kind: "server", message: "Bad endpoint" });
    expect(mapped.fields["clients[0].capture"]).toEqual({ kind: "server", message: "Missing executable" });
    expect(mapped.other).toEqual(["General problem"]);
  });

  it("validates bare host names and parses multiline capture commands", () => {
    expect(isHostName("dev-box.local")).toBe(true);
    expect(isHostName("http://dev-box")).toBe(false);
    expect(isHostName("dev-box:18888")).toBe(false);
    expect(isHostName("foo.-bar")).toBe(false);
    expect(isHostName("a-.b")).toBe(false);
    expect(isHostName("192.168.1.10")).toBe(false);
    expect(parseCapture("  python3 \n\n /tmp/p.py \n")).toEqual(["python3", "/tmp/p.py"]);
    expect(parseCapture("   \n  ")).toBeNull();
  });

  it("preserves whitespace and newlines in embedding queryPrefix and clears when blank", () => {
    const doc = sampleDocument();
    const form = formOf(doc);

    // Whitespace-only input when unset produces no change.
    expect(changesOf(doc, { ...form, embedding: { ...form.embedding, queryPrefix: "   \n " } })).toEqual({});

    const prefix = "Instruct: Retrieve passages\nQuery: ";
    const setDiff = changesOf(doc, {
      ...form,
      embedding: { ...form.embedding, queryPrefix: "Instruct: Retrieve passages\r\nQuery: " },
    });
    expect(setDiff).toEqual({ embedding: { queryPrefix: prefix } });

    const withSaved = sampleDocument({ embedding: { ...doc.embedding, queryPrefix: prefix } });
    const cleared = changesOf(withSaved, {
      ...formOf(withSaved),
      embedding: { ...formOf(withSaved).embedding, queryPrefix: "   " },
    });
    expect(cleared).toEqual({ embedding: { queryPrefix: "" } });

    const rebased = rebaseForm(
      doc,
      { ...form, embedding: { ...form.embedding, queryPrefix: prefix } },
      sampleDocument({ hash: "h2", topK: setting(9, 5, "file") }),
    );
    expect(rebased.embedding.queryPrefix).toBe(prefix);
    expect(rebased.topK).toBe("9");
  });
});
