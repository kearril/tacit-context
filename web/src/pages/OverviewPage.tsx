import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  AlertTriangle,
  ArrowRight,
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  GitBranch,
  Layers,
  RefreshCw,
  RotateCw,
} from "lucide-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router";
import { api, call } from "@/api/client";
import { queryKeys, restartAndWait, useStatus, useSyncMutation } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ClientIcon } from "@/components/ClientIcon";
import { Alert, AlertAction, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyTitle } from "@/components/ui/empty";
import { Separator } from "@/components/ui/separator";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { clientDisplayName, copy } from "@/copy";
import { dateKey, formatClock, formatDayHeading, shiftDateKey, type TacitStatus } from "@/lib/format";
import { paths, rawSessionPath, workstreamPath } from "@/lib/routes";
import { useTransientMessage } from "@/lib/use-transient-message";
import { cn } from "@/lib/utils";

const t = copy.overview;

function timeZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";
  } catch {
    return "UTC";
  }
}

interface HealthBannerInfo {
  readonly tone: "ok" | "warn" | "error";
  readonly title: string;
  readonly detail?: string;
  readonly action?: "settings" | "logs" | "restart";
}

function resolveHealth(status: TacitStatus): HealthBannerInfo {
  if (status.restartProblem) {
    return {
      tone: "error",
      title: t.restartProblem(status.restartProblem),
      action: "logs",
    };
  }
  if (status.restartNeeded) {
    return {
      tone: "warn",
      title: t.restartNeeded,
      action: "restart",
    };
  }
  const missingModels: string[] = [];
  if (!status.embedding) {
    missingModels.push("Embedding");
  }
  if (!status.decision) {
    missingModels.push("Decision");
  }
  if (missingModels.length > 0) {
    return {
      tone: "warn",
      title: t.modelMissing(missingModels.join(" / ")),
      action: "settings",
    };
  }
  const brokenRepo = status.repos.find((r) => r.state === "paused" || r.state === "offline");
  if (brokenRepo) {
    return {
      tone: "warn",
      title: t.repoIssue(t.side.repoNames[brokenRepo.repo] ?? brokenRepo.repo, brokenRepo.state),
      detail: brokenRepo.message ?? undefined,
      action: "logs",
    };
  }
  return { tone: "ok", title: t.healthy };
}

type TimelineItem =
  | {
      readonly kind: "session";
      readonly at: string;
      readonly id: string;
      readonly client: string;
      readonly machine: string;
      readonly title: string;
    }
  | {
      readonly kind: "write";
      readonly at: string;
      readonly op: string;
      readonly target: string | null;
      readonly excerpt: string | null;
    };

export function OverviewPage() {
  useDocumentTitle(t.title);
  const qc = useQueryClient();
  const today = useMemo(() => dateKey(new Date()), []);
  const tz = useMemo(() => timeZone(), []);
  const [selectedDate, setSelectedDate] = useState(today);
  const [restarting, setRestarting] = useState(false);
  const [restartMsg, setRestartMsg] = useState<string | null>(null);
  const syncNotice = useTransientMessage();
  const restartAbortRef = useRef<AbortController | null>(null);

  useEffect(() => () => restartAbortRef.current?.abort(), []);

  const status = useStatus();
  const syncMutation = useSyncMutation();

  const workstreams = useQuery({
    queryKey: queryKeys.workstreams,
    queryFn: () => call(api.GET("/api/workstreams")),
    staleTime: 15_000,
  });

  const rangeFrom = useMemo(() => shiftDateKey(today, -29), [today]);
  const recentDays = useQuery({
    queryKey: queryKeys.activityDays(rangeFrom, today),
    queryFn: () => call(api.GET("/api/activity/days", { params: { query: { from: rangeFrom, to: today, zone: tz } } })),
    staleTime: 30_000,
  });

  const dayActivity = useQuery({
    queryKey: queryKeys.activityDay(selectedDate),
    queryFn: () =>
      call(api.GET("/api/activity/{date}", { params: { path: { date: selectedDate }, query: { zone: tz } } })),
    staleTime: 15_000,
  });

  const activeWorkstreams = useMemo(
    () => (workstreams.data?.workstreams ?? []).filter((ws) => ws.status === "active"),
    [workstreams.data],
  );

  const timeline = useMemo<TimelineItem[]>(() => {
    const data = dayActivity.data;
    if (!data) {
      return [];
    }
    const items: TimelineItem[] = [
      ...data.sessions.map((s) => ({
        kind: "session" as const,
        at: s.ended,
        id: s.id,
        client: s.client,
        machine: s.machine,
        title: s.title,
      })),
      ...data.writes.map((w) => ({
        kind: "write" as const,
        at: w.at,
        op: w.kind,
        target: w.target,
        excerpt: w.excerpt,
      })),
    ];
    return items.sort((a, b) => new Date(b.at).getTime() - new Date(a.at).getTime());
  }, [dayActivity.data]);

  const activeRecentDates = useMemo(() => {
    const days = recentDays.data?.days ?? [];
    return [...days].reverse().slice(0, 7);
  }, [recentDays.data]);

  const health = status.data ? resolveHealth(status.data) : null;

  async function handleRestart() {
    if (!status.data || restarting) {
      return;
    }
    restartAbortRef.current?.abort();
    const controller = new AbortController();
    restartAbortRef.current = controller;
    setRestarting(true);
    setRestartMsg(null);
    try {
      const outcome = await restartAndWait(status.data.generation, { signal: controller.signal });
      if (outcome.aborted) {
        return;
      }
      if (outcome.ok) {
        await qc.invalidateQueries({ queryKey: queryKeys.status });
      } else {
        setRestartMsg(
          outcome.problem === "timeout"
            ? copy.settings.restart.timeout
            : copy.settings.restart.failed(outcome.problem ?? ""),
        );
      }
    } catch (err) {
      if (!controller.signal.aborted) {
        setRestartMsg(copy.settings.restart.failed(err instanceof Error ? err.message : String(err)));
      }
    } finally {
      if (!controller.signal.aborted) {
        setRestarting(false);
      }
    }
  }

  function handleSync() {
    syncNotice.clear();
    syncMutation.mutate("all", {
      onSuccess: () => syncNotice.show(t.syncDone),
      onError: (err) => syncNotice.show(err instanceof Error ? err.message : String(err), 4000),
    });
  }

  const ctx = status.data?.context;
  const hasEmbedding = status.data?.embedding !== null && status.data?.embedding !== undefined;
  const vectorPct =
    ctx && hasEmbedding && ctx.totalChunks > 0 ? Math.round((ctx.embeddedChunks / ctx.totalChunks) * 100) : null;

  return (
    <div className="flex-1 overflow-y-auto">
      <div className="mx-auto flex max-w-6xl flex-col gap-7 px-8 py-7">
        {/* Top bar: title + health state + quick sync */}
        <header className="flex flex-wrap items-center justify-between gap-4">
          <div className="flex items-center gap-3">
            <h1 className="text-xl font-semibold tracking-[-0.02em]">{t.title}</h1>
            {status.data && (
              <span className="font-mono text-xs text-muted-foreground">
                {status.data.machine}
                {status.data.description ? ` · ${status.data.description}` : ""}
              </span>
            )}
          </div>
          <div className="flex items-center gap-2.5">
            {syncNotice.message && (
              <span role="status" aria-live="polite" className="text-xs text-muted-foreground">
                {syncNotice.message}
              </span>
            )}
            <Button
              variant="outline"
              size="sm"
              className="pressable"
              disabled={syncMutation.isPending}
              onClick={handleSync}
            >
              {syncMutation.isPending ? <Spinner data-icon="inline-start" /> : <RefreshCw data-icon="inline-start" />}
              {syncMutation.isPending ? t.syncing : t.syncNow}
            </Button>
          </div>
        </header>

        {/* Health strip */}
        {status.isPending ? (
          <Skeleton className="h-11 w-full rounded-lg" />
        ) : status.isError ? (
          <Alert variant="destructive">
            <AlertTriangle />
            <AlertTitle>{copy.common.loadFailed(status.error.message)}</AlertTitle>
          </Alert>
        ) : health && health.tone !== "ok" ? (
          <Alert variant={health.tone === "error" ? "destructive" : "default"}>
            <AlertTriangle />
            <AlertTitle>{health.title}</AlertTitle>
            {(health.detail || restartMsg) && <AlertDescription>{restartMsg ?? health.detail}</AlertDescription>}
            {health.action && (
              <AlertAction>
                {health.action === "settings" && (
                  <Button
                    render={<Link to={paths.settings} />}
                    nativeButton={false}
                    variant="outline"
                    size="xs"
                    className="no-underline"
                  >
                    {t.goSettings}
                  </Button>
                )}
                {health.action === "logs" && (
                  <Button
                    render={<Link to={paths.logs} />}
                    nativeButton={false}
                    variant="outline"
                    size="xs"
                    className="no-underline"
                  >
                    {t.goLogs}
                  </Button>
                )}
                {health.action === "restart" && (
                  <Button variant="default" size="xs" disabled={restarting} onClick={() => void handleRestart()}>
                    {restarting ? <Spinner data-icon="inline-start" /> : <RotateCw data-icon="inline-start" />}
                    {restarting ? t.restarting : t.restartNow}
                  </Button>
                )}
              </AlertAction>
            )}
          </Alert>
        ) : health ? (
          <div className="flex items-center gap-2 text-[13px] text-muted-foreground">
            <CheckCircle2 className="size-4 text-status-ok" aria-hidden="true" />
            <span className="text-foreground">{health.title}</span>
            <span className="text-border">·</span>
            <span className="font-mono text-xs tabular-nums">{status.data?.listener}</span>
          </div>
        ) : null}

        {/* Four context metrics in a flat horizontal strip */}
        {ctx && (
          <section
            aria-label={t.metricsLabel}
            className="grid grid-cols-2 divide-y divide-border rounded-lg border border-border bg-surface/40 sm:grid-cols-4 sm:divide-x sm:divide-y-0"
          >
            <Link to={paths.pages} className="flex flex-col gap-1 px-4 py-3.5 transition-colors hover:bg-muted/60">
              <span className="text-xs text-muted-foreground">{t.metrics.pages}</span>
              <span className="text-2xl font-semibold tracking-tight tabular-nums">{ctx.pages}</span>
            </Link>
            <Link
              to={paths.workstreams}
              className="flex flex-col gap-1 px-4 py-3.5 transition-colors hover:bg-muted/60"
            >
              <span className="text-xs text-muted-foreground">{t.metrics.workstreams}</span>
              <div className="flex items-baseline gap-2">
                <span className="text-2xl font-semibold tracking-tight tabular-nums">{ctx.activeWorkstreams}</span>
                <span className="text-xs text-muted-foreground tabular-nums">
                  {t.metrics.workstreamsTotal(ctx.totalWorkstreams)}
                </span>
              </div>
            </Link>
            <Link to={paths.raw} className="flex flex-col gap-1 px-4 py-3.5 transition-colors hover:bg-muted/60">
              <span className="text-xs text-muted-foreground">{t.metrics.transcripts}</span>
              <span className="text-2xl font-semibold tracking-tight tabular-nums">{ctx.totalTranscripts}</span>
            </Link>
            <div className="flex flex-col gap-1 px-4 py-3.5">
              <span className="text-xs text-muted-foreground">{t.metrics.vectors}</span>
              {hasEmbedding ? (
                <div className="flex items-baseline gap-2">
                  <span className="text-2xl font-semibold tracking-tight tabular-nums">
                    {vectorPct !== null ? `${vectorPct}%` : "0%"}
                  </span>
                  <span className="font-mono text-xs text-muted-foreground tabular-nums">
                    {ctx.embeddedChunks}/{ctx.totalChunks}
                  </span>
                </div>
              ) : (
                <span className="pt-1 text-sm text-muted-foreground">{t.metrics.vectorsUnconfigured}</span>
              )}
            </div>
          </section>
        )}

        {/* Two-column body: Activity timeline (left) + Side status column (right) */}
        <div className="grid grid-cols-1 gap-10 lg:grid-cols-[minmax(0,1fr)_300px]">
          {/* Left: Activity timeline */}
          <section className="flex min-w-0 flex-col gap-4">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-center gap-2.5">
                <h2 className="text-[15px] font-semibold tracking-[-0.01em]">{t.activity.heading}</h2>
                <span className="text-sm text-muted-foreground">{formatDayHeading(selectedDate, today)}</span>
                <span className="font-mono text-xs text-muted-foreground tabular-nums">{selectedDate}</span>
              </div>
              <div className="flex items-center gap-1">
                <Button
                  variant="ghost"
                  size="icon-sm"
                  aria-label={t.activity.prevDay}
                  onClick={() => setSelectedDate((d) => shiftDateKey(d, -1))}
                >
                  <ChevronLeft />
                </Button>
                <input
                  type="date"
                  aria-label={t.activity.pickDate}
                  max={today}
                  value={selectedDate}
                  onChange={(event) => {
                    if (event.target.value) {
                      setSelectedDate(event.target.value);
                    }
                  }}
                  className="h-7 rounded-md border border-input bg-transparent px-2.5 font-mono text-xs text-foreground tabular-nums outline-none focus-visible:border-ring focus-visible:ring-2 focus-visible:ring-ring/40"
                />
                <Button
                  variant="ghost"
                  size="icon-sm"
                  aria-label={t.activity.nextDay}
                  disabled={selectedDate >= today}
                  onClick={() => setSelectedDate((d) => shiftDateKey(d, 1))}
                >
                  <ChevronRight />
                </Button>
                {selectedDate !== today && (
                  <Button variant="ghost" size="xs" onClick={() => setSelectedDate(today)}>
                    {t.activity.today}
                  </Button>
                )}
              </div>
            </div>

            {activeRecentDates.length > 0 && (
              <div className="flex flex-wrap items-center gap-1.5">
                {activeRecentDates.map((d) => (
                  <button
                    key={d.date}
                    type="button"
                    onClick={() => setSelectedDate(d.date)}
                    className={cn(
                      "rounded-md border px-2 py-0.5 font-mono text-[11.5px] tabular-nums transition-colors",
                      d.date === selectedDate
                        ? "border-primary/40 bg-accent text-accent-foreground"
                        : "border-transparent bg-muted/60 text-muted-foreground hover:bg-muted hover:text-foreground",
                    )}
                  >
                    {d.date.slice(5)} ({d.sessions})
                  </button>
                ))}
              </div>
            )}

            <Separator />

            {dayActivity.isPending ? (
              <div className="flex flex-col gap-3 py-2">
                <Skeleton className="h-12 w-full" />
                <Skeleton className="h-12 w-full" />
                <Skeleton className="h-12 w-4/5" />
              </div>
            ) : dayActivity.isError ? (
              <Alert variant="destructive">
                <AlertTriangle />
                <AlertTitle>{copy.common.loadFailed(dayActivity.error.message)}</AlertTitle>
              </Alert>
            ) : timeline.length === 0 ? (
              <Empty className="py-10">
                <EmptyHeader>
                  <EmptyTitle>{t.activity.empty}</EmptyTitle>
                  <EmptyDescription>
                    {selectedDate === today ? t.activity.emptyTodayDesc : t.activity.emptyDateDesc(selectedDate)}
                  </EmptyDescription>
                </EmptyHeader>
              </Empty>
            ) : (
              <ul className="flex flex-col divide-y divide-border">
                {timeline.map((item, idx) =>
                  item.kind === "session" ? (
                    <li key={`s-${item.id}-${idx}`}>
                      <Link
                        to={rawSessionPath(item.id)}
                        className="group -mx-2 flex items-start gap-3 rounded-md px-2 py-3 transition-colors hover:bg-muted/40"
                      >
                        <span className="mt-0.5 flex size-6 shrink-0 items-center justify-center rounded-md bg-muted">
                          <ClientIcon client={item.client} />
                        </span>
                        <div className="min-w-0 flex-1">
                          <p className="truncate text-[13.5px] font-medium text-foreground group-hover:text-primary">
                            {item.title || item.id}
                          </p>
                          <p className="mt-0.5 flex items-center gap-2 text-xs text-muted-foreground">
                            <span>{clientDisplayName(item.client)}</span>
                            <span>·</span>
                            <span className="font-mono">{item.machine}</span>
                          </p>
                        </div>
                        <span className="shrink-0 pt-0.5 font-mono text-xs text-muted-foreground tabular-nums">
                          {formatClock(item.at)}
                        </span>
                      </Link>
                    </li>
                  ) : (
                    <li key={`w-${item.target ?? idx}-${item.at}`}>
                      <Link
                        to={item.target ? workstreamPath(item.target) : paths.workstreams}
                        className="group -mx-2 flex items-start gap-3 rounded-md px-2 py-3 transition-colors hover:bg-muted/40"
                      >
                        <span className="mt-0.5 flex size-6 shrink-0 items-center justify-center rounded-md bg-accent text-accent-foreground">
                          <Layers className="size-3.5" aria-hidden="true" />
                        </span>
                        <div className="min-w-0 flex-1">
                          <div className="flex items-center gap-2">
                            <span className="text-[13.5px] font-medium text-foreground group-hover:text-primary">
                              {item.target ?? "workstream"}
                            </span>
                            <Badge variant="secondary" className="h-4.5 px-1.5 text-[11px]">
                              {item.op === "ws-new" ? t.activity.wsNew : t.activity.wsUpdate}
                            </Badge>
                          </div>
                          {item.excerpt && (
                            <p className="mt-0.5 line-clamp-2 text-xs text-muted-foreground">{item.excerpt}</p>
                          )}
                        </div>
                        <span className="shrink-0 pt-0.5 font-mono text-xs text-muted-foreground tabular-nums">
                          {formatClock(item.at)}
                        </span>
                      </Link>
                    </li>
                  ),
                )}
              </ul>
            )}
          </section>

          {/* Right: Active workstreams, dual repos, clients */}
          <aside className="flex flex-col gap-6 lg:border-l lg:border-border lg:pl-7">
            {/* Active Workstreams */}
            <section className="flex flex-col gap-2.5">
              <div className="flex items-center justify-between">
                <h2 className="text-[13px] font-semibold text-foreground">{t.side.activeWorkstreams}</h2>
                <Link
                  to={paths.workstreams}
                  className="inline-flex items-center gap-1 text-xs text-muted-foreground hover:text-foreground"
                >
                  <span>{copy.common.all}</span>
                  <ArrowRight className="size-3" />
                </Link>
              </div>
              {workstreams.isPending ? (
                <Skeleton className="h-16 w-full" />
              ) : activeWorkstreams.length === 0 ? (
                <p className="text-xs text-muted-foreground">{t.side.noActiveWorkstreams}</p>
              ) : (
                <ul className="flex flex-col gap-1.5">
                  {activeWorkstreams.map((ws) => (
                    <li key={ws.name}>
                      <Link
                        to={workstreamPath(ws.name)}
                        className="group -mx-2 flex flex-col gap-0.5 rounded-md px-2 py-1.5 transition-colors hover:bg-muted/60"
                      >
                        <span className="text-[13px] font-medium text-foreground group-hover:text-primary">
                          {ws.name}
                        </span>
                        {ws.summary && <span className="line-clamp-2 text-xs text-muted-foreground">{ws.summary}</span>}
                      </Link>
                    </li>
                  ))}
                </ul>
              )}
            </section>

            <Separator />

            {/* Dual repos */}
            {status.data && (
              <section className="flex flex-col gap-2.5">
                <h2 className="text-[13px] font-semibold text-foreground">{t.side.repos}</h2>
                <ul className="flex flex-col gap-2">
                  {status.data.repos.map((repo) => (
                    <li key={repo.repo} className="flex items-center justify-between gap-2 text-xs">
                      <span className="flex items-center gap-1.5 font-mono text-foreground">
                        <GitBranch className="size-3.5 text-muted-foreground" aria-hidden="true" />
                        {t.side.repoNames[repo.repo] ?? repo.repo}
                      </span>
                      <div className="flex items-center gap-1.5">
                        {repo.ahead > 0 && (
                          <span className="font-mono text-[11px] text-status-warn tabular-nums">
                            {t.side.ahead(repo.ahead)}
                          </span>
                        )}
                        <Badge
                          variant={repo.state === "paused" || repo.state === "offline" ? "destructive" : "secondary"}
                          className="h-5 px-1.5 text-[11px]"
                        >
                          {t.side.repoStates[repo.state] ?? repo.state}
                        </Badge>
                      </div>
                    </li>
                  ))}
                </ul>
              </section>
            )}

            <Separator />

            {/* Clients */}
            {status.data && (
              <section className="flex flex-col gap-2.5">
                <h2 className="text-[13px] font-semibold text-foreground">{t.side.clients}</h2>
                {status.data.clients.length === 0 ? (
                  <p className="text-xs text-muted-foreground">{t.side.noClients}</p>
                ) : (
                  <ul className="flex flex-col gap-2">
                    {status.data.clients.map((client) => (
                      <li key={client.name} className="flex items-center justify-between gap-2 text-xs">
                        <span className="flex min-w-0 items-center gap-2">
                          <ClientIcon client={client.name} />
                          <span className="truncate text-foreground">{clientDisplayName(client.name)}</span>
                        </span>
                        <div className="flex shrink-0 items-center gap-1.5">
                          <Badge variant={client.injected ? "secondary" : "outline"} className="h-5 px-1.5 text-[11px]">
                            {client.injected ? t.side.injected : t.side.notInjected}
                          </Badge>
                          {client.captured && (
                            <Badge variant="outline" className="h-5 px-1.5 text-[11px]">
                              {t.side.capturing}
                            </Badge>
                          )}
                        </div>
                      </li>
                    ))}
                  </ul>
                )}
              </section>
            )}
          </aside>
        </div>
      </div>
    </div>
  );
}
