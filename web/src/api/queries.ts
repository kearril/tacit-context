import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, call } from "./client";
import type { components } from "./schema";

export type ServiceLogDay = components["schemas"]["ServiceLogDay"];
export type ServiceLogEntry = components["schemas"]["ServiceLogEntry"];

export const queryKeys = {
  status: ["status"] as const,
  updateCheck: ["update-check"] as const,
  persona: ["persona"] as const,
  workstreams: ["workstreams"] as const,
  workstream: (name: string) => ["workstream", name] as const,
  pages: ["pages"] as const,
  page: (slug: string) => ["page", slug] as const,
  rawSessions: ["raw-sessions"] as const,
  rawLines: (id: string, from: number, limit: number) => ["raw-lines", id, from, limit] as const,
  activityDays: (from: string, to: string) => ["activity-days", from, to] as const,
  activityDay: (date: string) => ["activity-day", date] as const,
  settings: ["settings"] as const,
  logs: ["logs"] as const,
  logDay: (date: string) => ["log-day", date] as const,
};

export function useStatus() {
  return useQuery({
    queryKey: queryKeys.status,
    queryFn: () => call(api.GET("/api/status")),
    staleTime: 10_000,
  });
}

export function useLatestRelease() {
  return useQuery({
    queryKey: queryKeys.updateCheck,
    queryFn: () => call(api.GET("/api/update-check")),
    staleTime: 60 * 60 * 1000,
    retry: false,
  });
}

export function useLogDays() {
  return useQuery({
    queryKey: queryKeys.logs,
    queryFn: () => call(api.GET("/api/logs")),
    staleTime: 30_000,
  });
}

export function useTodayWarnings() {
  return useQuery({
    queryKey: ["today-warnings"],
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
      void qc.invalidateQueries({ queryKey: queryKeys.workstreams });
      void qc.invalidateQueries({ queryKey: queryKeys.pages });
      void qc.invalidateQueries({ queryKey: queryKeys.rawSessions });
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
    },
  });
}

export interface RestartOutcome {
  readonly ok: boolean;
  readonly problem: string | null;
}

/** Triggers in-process restart and polls `/api/status` until generation increments or timeout elapses. */
export async function restartAndWait(
  previousGeneration: number,
  options?: { readonly timeoutMs?: number; readonly pollMs?: number },
): Promise<RestartOutcome> {
  const timeoutMs = options?.timeoutMs ?? 20_000;
  const pollMs = options?.pollMs ?? 300;
  await call(api.POST("/api/restart"));
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    await new Promise((resolve) => setTimeout(resolve, pollMs));
    try {
      const status = await call(api.GET("/api/status"));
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
