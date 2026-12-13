import type { SettingsDocument } from "./draft";

// A settings document as the service answers it, for the settings page's tests: two clients, the embedding model set
// with a key in config.yaml, the decision model not configured, everything else at its default.

const setting = <T>(value: T, fallback: T = value, editable = true) =>
  ({ value, default: fallback, source: value === fallback ? "default" : "file", editable }) as const;

export function testDocument(overrides: Partial<SettingsDocument> = {}): SettingsDocument {
  return {
    hash: "hash-1",
    restartNeeded: false,
    port: setting(18888, 18888, false),
    allowedHosts: setting<string[]>([], []),
    machineName: { value: "workstation", default: "workstation", source: "file", editable: false },
    description: setting<string | null>(null),
    memoryPath: setting("/home/me/.tacit/memory", "/home/me/.tacit/memory", false),
    rawPath: setting("/home/me/.tacit/raw", "/home/me/.tacit/raw", false),
    scanMinutes: setting(15),
    idleMinutes: setting(5),
    pullMinutes: setting(5),
    clients: {
      value: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          sessionsDir: "~/.claude/projects",
          capture: ["python3", "~/.tacit/plugins/claude.py"],
        },
        { name: "codex", contextFile: "~/.codex/AGENTS.md", sessionsDir: null, capture: null },
      ],
      default: [],
      source: "file",
      editable: true,
    },
    embedding: {
      url: "http://127.0.0.1:9000/v1/embeddings",
      model: "bge-m3",
      provider: "generic",
      apiKey: { source: "configFile", variable: "TACIT_EMBEDDING_API_KEY" },
    },
    decision: {
      url: null,
      model: null,
      provider: "generic",
      apiKey: { source: null, variable: "TACIT_DECISION_API_KEY" },
    },
    topK: setting(5),
    abstainThreshold: setting(0.8),
    presets: [
      {
        name: "claude",
        label: "Claude Code",
        contextFile: "/home/me/.claude/CLAUDE.md",
        sessionsDir: "/home/me/.claude/projects",
      },
      { name: "codex", label: "Codex", contextFile: "/home/me/.codex/AGENTS.md", sessionsDir: null },
      {
        name: "omp",
        label: "Oh My Pi",
        contextFile: "/home/me/.omp/agent/AGENTS.md",
        sessionsDir: "/home/me/.omp/agent/sessions",
      },
      { name: "hermes", label: "Hermes", contextFile: "/home/me/.hermes/SOUL.md", sessionsDir: null },
    ],
    ...overrides,
  };
}
