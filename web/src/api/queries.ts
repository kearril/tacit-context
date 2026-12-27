import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useCallback, useEffect, useRef, useSyncExternalStore } from "react";
import { copy } from "@/copy";
import { api, call } from "./client";
import type { components } from "./schema";

export type ServiceLogDay = components["schemas"]["ServiceLogDay"];

export const queryKeys = {
  status: ["status"] as const,
  graph: ["graph"] as const,
  persona: ["persona"] as const,
  workstreams: ["workstreams"] as const,
  workstreamPrefix: ["workstream"] as const,
  workstream: (name: string) => ["workstream", name] as const,
  pages: ["pages"] as const,
  pagePrefix: ["page"] as const,
  page: (slug: string) => ["page", slug] as const,
  rawSessions: ["raw-sessions"] as const,
  rawTranscriptPrefix: ["raw-transcript"] as const,
  rawTranscript: (id: string | null) => ["raw-transcript", id] as const,
  rawOutlinePrefix: ["raw-outline"] as const,
  rawOutline: (id: string | null) => ["raw-outline", id] as const,
  settings: ["settings"] as const,
  logs: ["logs"] as const,
  serviceLogsPrefix: ["service-logs"] as const,
  serviceLogs: (dates: readonly string[]) => ["service-logs", dates] as const,
  todayWarnings: ["today-warnings"] as const,
};

export function useStatus() {
  return useQuery({
    queryKey: queryKeys.status,
    queryFn: () => call(api.GET("/api/status")),
    staleTime: 10_000,
  });
}

export function useGraph() {
  return useQuery({
    queryKey: queryKeys.graph,
    queryFn: () => call(api.GET("/api/graph")),
    staleTime: 15_000,
  });
}

export function useTodayWarnings() {
  return useQuery({
    queryKey: queryKeys.todayWarnings,
    queryFn: async () => {
      const days = await call(api.GET("/api/logs"));
      const latest = days.dates[0];
      if (!latest || latest !== days.today) {
        return { count: 0, day: null as ServiceLogDay | null };
      }
      const detail = await call(api.GET("/api/logs/{date}", { params: { path: { date: latest } } }));
      const warnEntries = detail.entries.filter((e) => e.level === "warning" || e.level === "error");
      return {
        count: warnEntries.length,
        day: detail,
      };
    },
    staleTime: 30_000,
    retry: false,
  });
}

export function useSyncMutation() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (repo: components["schemas"]["SyncTarget"] = "all") => call(api.POST("/api/sync", { body: { repo } })),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      void qc.invalidateQueries({ queryKey: queryKeys.graph });
      void qc.invalidateQueries({ queryKey: queryKeys.persona });
      void qc.invalidateQueries({ queryKey: queryKeys.workstreams });
      void qc.invalidateQueries({ queryKey: queryKeys.workstreamPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.pages });
      void qc.invalidateQueries({ queryKey: queryKeys.pagePrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.rawSessions });
      void qc.invalidateQueries({ queryKey: queryKeys.rawTranscriptPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.rawOutlinePrefix });
    },
  });
}

export function useReindexMutation() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => call(api.POST("/api/reindex")),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      void qc.invalidateQueries({ queryKey: queryKeys.graph });
    },
  });
}

export function useRawScanMutation() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => call(api.POST("/api/raw/scan", { body: {} })),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: queryKeys.rawSessions });
      void qc.invalidateQueries({ queryKey: queryKeys.rawTranscriptPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.rawOutlinePrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.graph });
    },
    onSettled: () => {
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      void qc.invalidateQueries({ queryKey: queryKeys.todayWarnings });
      void qc.invalidateQueries({ queryKey: queryKeys.logs });
      void qc.invalidateQueries({ queryKey: queryKeys.serviceLogsPrefix });
    },
  });
}

export function useClearRawMutation() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (target?: { readonly id?: string; readonly client?: string }) =>
      call(api.POST("/api/raw/clear", { body: target ? { id: target.id, client: target.client } : {} })),
    onSuccess: (_res, target) => {
      if (target?.id) {
        qc.removeQueries({ queryKey: queryKeys.rawTranscript(target.id) });
        qc.removeQueries({ queryKey: queryKeys.rawOutline(target.id) });
        qc.setQueryData<components["schemas"]["RawSessionsReply"]>(queryKeys.rawSessions, (prev) => {
          if (!prev) return prev;
          const sessions = prev.sessions.filter((s) => s.id !== target.id);
          const removed = prev.sessions.length - sessions.length;
          return { ...prev, sessions, total: Math.max(0, prev.total - removed) };
        });
      }
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      void qc.invalidateQueries({ queryKey: queryKeys.rawSessions });
      void qc.invalidateQueries({ queryKey: queryKeys.rawTranscriptPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.rawOutlinePrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.graph });
    },
  });
}

interface RestartOutcome {
  readonly ok: boolean;
  readonly problem: string | null;
  readonly aborted?: boolean;
}

function waitMs(ms: number, signal?: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    if (signal?.aborted) {
      resolve();
      return;
    }
    const timer = setTimeout(() => {
      signal?.removeEventListener("abort", onAbort);
      resolve();
    }, ms);
    const onAbort = () => {
      clearTimeout(timer);
      resolve();
    };
    signal?.addEventListener("abort", onAbort, { once: true });
  });
}

function createRequestTimeoutSignal(
  parent: AbortSignal | undefined,
  timeoutMs: number,
): {
  readonly signal: AbortSignal;
  readonly cleanup: () => void;
} {
  const controller = new AbortController();
  const onParentAbort = () => controller.abort(parent?.reason);
  if (parent) {
    if (parent.aborted) {
      controller.abort(parent.reason);
      return { signal: controller.signal, cleanup: () => {} };
    }
    parent.addEventListener("abort", onParentAbort, { once: true });
  }
  const timer = setTimeout(() => controller.abort(new Error("Request timeout")), Math.max(1, timeoutMs));
  return {
    signal: controller.signal,
    cleanup: () => {
      clearTimeout(timer);
      parent?.removeEventListener("abort", onParentAbort);
    },
  };
}

/** Triggers in-process restart and polls `/api/status` until generation increments, aborted, or timeout elapses. */
async function restartAndWait(
  previousGeneration: number,
  options?: { readonly timeoutMs?: number; readonly pollMs?: number; readonly signal?: AbortSignal },
): Promise<RestartOutcome> {
  const timeoutMs = options?.timeoutMs ?? 20_000;
  const pollMs = options?.pollMs ?? 300;
  const signal = options?.signal;
  let baselineGeneration = previousGeneration;
  try {
    const req = createRequestTimeoutSignal(signal, 2_000);
    try {
      const latest = await call(api.GET("/api/status", { signal: req.signal }));
      baselineGeneration = Math.max(baselineGeneration, latest.generation);
    } finally {
      req.cleanup();
    }
  } catch {
    if (signal?.aborted) {
      return { ok: false, problem: null, aborted: true };
    }
  }
  await call(api.POST("/api/restart", { signal }));
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if (signal?.aborted) {
      return { ok: false, problem: null, aborted: true };
    }
    await waitMs(pollMs, signal);
    if (signal?.aborted) {
      return { ok: false, problem: null, aborted: true };
    }
    const remaining = deadline - Date.now();
    if (remaining <= 0) {
      break;
    }
    const req = createRequestTimeoutSignal(signal, Math.min(3_000, remaining));
    try {
      const status = await call(api.GET("/api/status", { signal: req.signal }));
      if (status.restartProblem) {
        return { ok: false, problem: status.restartProblem };
      }
      if (status.generation > baselineGeneration) {
        return { ok: true, problem: null };
      }
    } catch {
      // Brief connection reset or slow rebind while Kestrel restarts is expected.
    } finally {
      req.cleanup();
    }
  }
  return { ok: false, problem: "timeout" };
}

interface ServiceRestartResult {
  readonly ok: boolean;
  readonly aborted: boolean;
  readonly message: string;
}

let restartActive = false;
const restartListeners = new Set<() => void>();

function setRestartActive(next: boolean) {
  if (restartActive === next) return;
  restartActive = next;
  for (const listener of restartListeners) {
    listener();
  }
}

function subscribeRestart(listener: () => void): () => void {
  restartListeners.add(listener);
  return () => restartListeners.delete(listener);
}

function getRestartSnapshot(): boolean {
  return restartActive;
}

/** Shared hook coordinating in-process restart across shell and settings views without concurrent restarts. */
export function useServiceRestart() {
  const qc = useQueryClient();
  const restarting = useSyncExternalStore(subscribeRestart, getRestartSnapshot, () => false);
  const abortRef = useRef<AbortController | null>(null);

  useEffect(
    () => () => {
      if (abortRef.current) {
        abortRef.current.abort();
        abortRef.current = null;
        setRestartActive(false);
      }
    },
    [],
  );

  const restart = useCallback(
    async (generation: number): Promise<ServiceRestartResult> => {
      if (restartActive) {
        return { ok: false, aborted: true, message: "" };
      }
      const controller = new AbortController();
      abortRef.current = controller;
      setRestartActive(true);
      try {
        const outcome = await restartAndWait(generation, { signal: controller.signal });
        if (outcome.aborted) {
          return { ok: false, aborted: true, message: "" };
        }
        if (outcome.ok) {
          await Promise.all([
            qc.invalidateQueries({ queryKey: queryKeys.status }),
            qc.invalidateQueries({ queryKey: queryKeys.settings }),
            qc.invalidateQueries({ queryKey: queryKeys.graph }),
            qc.invalidateQueries({ queryKey: queryKeys.persona }),
            qc.invalidateQueries({ queryKey: queryKeys.workstreams }),
            qc.invalidateQueries({ queryKey: queryKeys.workstreamPrefix }),
            qc.invalidateQueries({ queryKey: queryKeys.pages }),
            qc.invalidateQueries({ queryKey: queryKeys.pagePrefix }),
            qc.invalidateQueries({ queryKey: queryKeys.rawSessions }),
            qc.invalidateQueries({ queryKey: queryKeys.rawTranscriptPrefix }),
            qc.invalidateQueries({ queryKey: queryKeys.rawOutlinePrefix }),
            qc.invalidateQueries({ queryKey: queryKeys.logs }),
            qc.invalidateQueries({ queryKey: queryKeys.todayWarnings }),
          ]);
          return { ok: true, aborted: false, message: copy.settings.restart.done };
        }
        void qc.invalidateQueries({ queryKey: queryKeys.status });
        void qc.invalidateQueries({ queryKey: queryKeys.settings });
        return {
          ok: false,
          aborted: false,
          message:
            outcome.problem === "timeout"
              ? copy.settings.restart.timeout
              : copy.settings.restart.failed(outcome.problem ?? ""),
        };
      } catch (err) {
        if (controller.signal.aborted) {
          return { ok: false, aborted: true, message: "" };
        }
        return {
          ok: false,
          aborted: false,
          message: copy.settings.restart.failed(err instanceof Error ? err.message : String(err)),
        };
      } finally {
        if (abortRef.current === controller) {
          abortRef.current = null;
          setRestartActive(false);
        }
      }
    },
    [qc],
  );

  return { restarting, restart };
}
