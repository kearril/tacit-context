import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, call } from "./client";
import type { components } from "./schema";

export type ServiceLogDay = components["schemas"]["ServiceLogDay"];

export const queryKeys = {
  status: ["status"] as const,
  updateCheck: ["update-check"] as const,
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
  activityDaysPrefix: ["activity-days"] as const,
  activityDays: (from: string, to: string) => ["activity-days", from, to] as const,
  activityDayPrefix: ["activity-day"] as const,
  activityDay: (date: string) => ["activity-day", date] as const,
  settings: ["settings"] as const,
  logs: ["logs"] as const,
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
      void qc.invalidateQueries({ queryKey: queryKeys.persona });
      void qc.invalidateQueries({ queryKey: queryKeys.workstreams });
      void qc.invalidateQueries({ queryKey: queryKeys.workstreamPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.pages });
      void qc.invalidateQueries({ queryKey: queryKeys.pagePrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.rawSessions });
      void qc.invalidateQueries({ queryKey: queryKeys.rawTranscriptPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.activityDaysPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.activityDayPrefix });
    },
  });
}

export function useReindexMutation() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => call(api.POST("/api/reindex")),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: queryKeys.status });
    },
  });
}

export function useRawScanMutation() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => call(api.POST("/api/raw/scan", { body: {} })),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      void qc.invalidateQueries({ queryKey: queryKeys.rawSessions });
      void qc.invalidateQueries({ queryKey: queryKeys.rawTranscriptPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.activityDaysPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.activityDayPrefix });
    },
  });
}

export function useClearRawMutation() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: () => call(api.POST("/api/raw/clear", { body: { confirm: true } })),
    onSuccess: () => {
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      void qc.invalidateQueries({ queryKey: queryKeys.rawSessions });
      void qc.invalidateQueries({ queryKey: queryKeys.rawTranscriptPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.activityDaysPrefix });
      void qc.invalidateQueries({ queryKey: queryKeys.activityDayPrefix });
    },
  });
}

export interface RestartOutcome {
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

/** Triggers in-process restart and polls `/api/status` until generation increments, aborted, or timeout elapses. */
export async function restartAndWait(
  previousGeneration: number,
  options?: { readonly timeoutMs?: number; readonly pollMs?: number; readonly signal?: AbortSignal },
): Promise<RestartOutcome> {
  const timeoutMs = options?.timeoutMs ?? 20_000;
  const pollMs = options?.pollMs ?? 300;
  const signal = options?.signal;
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
    try {
      const status = await call(api.GET("/api/status", { signal }));
      if (status.restartProblem) {
        return { ok: false, problem: status.restartProblem };
      }
      if (status.generation > previousGeneration) {
        return { ok: true, problem: null };
      }
    } catch {
      // Brief connection reset while Kestrel rebinds is expected.
    }
  }
  return { ok: false, problem: "timeout" };
}
