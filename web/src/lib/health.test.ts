import { describe, expect, it } from "bun:test";
import type { TacitStatus } from "./format";
import { collectHealthNotices, resolveHealth } from "./health";

function baseStatus(overrides: Partial<TacitStatus> = {}): TacitStatus {
  return {
    version: "2.4.0",
    generation: 1,
    pid: 1234,
    managed: false,
    machine: "workstation",
    description: null,
    listener: null,
    restartNeeded: false,
    restartProblem: null,
    embedding: { url: "http://127.0.0.1:8000/v1", model: "bge-m3", key: null },
    decision: { url: "http://127.0.0.1:8001/v1", model: "jev-latest", key: null },
    transcripts: 1,
    scanMinutes: 15,
    context: {
      pages: 1,
      activeWorkstreams: 1,
      totalWorkstreams: 1,
      totalTranscripts: 1,
      embeddedChunks: 1,
      totalChunks: 1,
    },
    repos: [
      { repo: "context", path: "/tmp/context", state: "synced", ahead: 0, message: null },
      { repo: "raw", path: "/tmp/raw", state: "local", ahead: 0, message: null },
    ],
    clients: [
      {
        name: "claude",
        contextFile: "~/.claude/CLAUDE.md",
        injected: true,
        captured: true,
        capture: {
          lastRunAt: "2026-12-25T05:00:00.000Z",
          lastOkAt: "2026-12-25T05:00:00.000Z",
          lastCapturedAt: "2026-12-25T04:00:00.000Z",
          lastError: null,
        },
      },
    ],
    files: { home: "/tmp/.tacit", config: "/tmp/.tacit/config.yaml", logs: "/tmp/.tacit/logs" },
    ...overrides,
  };
}

describe("resolveHealth", () => {
  it("ranks capture plugin errors above generic warningCount and lists all failing clients", () => {
    const status = baseStatus({
      clients: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          injected: true,
          captured: true,
          capture: {
            lastRunAt: "2026-12-25T05:00:00.000Z",
            lastOkAt: null,
            lastCapturedAt: null,
            lastError: "Plugin exited with code 1: boom",
          },
        },
        {
          name: "omp",
          contextFile: "~/.omp/AGENTS.md",
          injected: true,
          captured: true,
          capture: {
            lastRunAt: "2026-12-25T05:00:00.000Z",
            lastOkAt: null,
            lastCapturedAt: null,
            lastError: "Plugin timed out after 60s.",
          },
        },
      ],
    });

    const summary = resolveHealth(status, 4);
    expect(summary.tone).toBe("warn");
    expect(summary.shortLabel).toBe("采集异常");
    expect(summary.title).toBe("Claude Code / Oh My Pi 采集异常");
    expect(summary.action).toBe("logs");
  });

  it("keeps broken repos higher priority than capture errors", () => {
    const status = baseStatus({
      repos: [{ repo: "raw", path: "/tmp/raw", state: "paused", ahead: 1, message: "conflict" }],
      clients: [
        {
          name: "claude",
          contextFile: "~/.claude/CLAUDE.md",
          injected: true,
          captured: true,
          capture: {
            lastRunAt: "2026-12-25T05:00:00.000Z",
            lastOkAt: null,
            lastCapturedAt: null,
            lastError: "Plugin exited with code 1.",
          },
        },
      ],
    });

    const summary = resolveHealth(status, 2);
    expect(summary.shortLabel).toBe("同步异常");
  });

  it("falls through to warningCount and ok when no capture errors exist", () => {
    expect(resolveHealth(baseStatus(), 3).shortLabel).toBe("3 告警");
    expect(resolveHealth(baseStatus(), 0).tone).toBe("ok");
  });

  it("collects all active notices in priority order instead of short-circuiting", () => {
    const status = baseStatus({
      embedding: null,
      repos: [{ repo: "raw", path: "/tmp/raw", state: "offline", ahead: 2, message: null }],
    });
    const notices = collectHealthNotices(status, 3);
    expect(notices.map((n) => n.id)).toEqual(["missing-models", "repo-raw", "today-warnings"]);
  });
});
