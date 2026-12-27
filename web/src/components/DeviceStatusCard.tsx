import { AlertTriangle, ArrowRight, Database, RefreshCw, RotateCw, ScanSearch } from "lucide-react";
import { Link } from "react-router";
import type { components } from "@/api/schema";
import { VectorCoverageRing } from "@/components/charts/VectorCoverageRing";
import { StatusDot } from "@/components/StatusIndicator";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Popover, PopoverContent, PopoverHeader, PopoverTitle, PopoverTrigger } from "@/components/ui/popover";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { TooltipHint } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { collectHealthNotices, type HealthNotice, resolveHealth } from "@/lib/health";
import { paths } from "@/lib/routes";
import { cn } from "@/lib/utils";

type TacitStatus = components["schemas"]["TacitStatus"];

const t = copy.overview;
const sp = t.statusPill;
const d = t.dashboard;

function repoTone(state?: string): "ok" | "muted" | "warn" | "error" {
  if (state === "synced") return "ok";
  if (state === "local") return "muted";
  if (state === "paused") return "warn";
  return "error";
}

function NoticeAction({
  notice,
  restartNeeded,
  restarting,
  onRestart,
}: {
  readonly notice: HealthNotice;
  readonly restartNeeded: boolean;
  readonly restarting: boolean;
  readonly onRestart: () => void;
}) {
  if (notice.action === "restart" && restartNeeded) {
    return (
      <Button type="button" size="xs" variant="default" disabled={restarting} onClick={onRestart} className="shrink-0">
        {restarting ? <Spinner data-icon="inline-start" /> : <RotateCw data-icon="inline-start" />}
        {restarting ? t.restarting : sp.restartTitle}
      </Button>
    );
  }
  if (notice.action === "logs") {
    return (
      <Link
        to={`${paths.settings}#logs`}
        className="inline-flex shrink-0 items-center gap-0.5 text-xs font-semibold text-primary no-underline hover:underline"
      >
        <span>{t.goLogs}</span>
        <ArrowRight className="size-3" aria-hidden="true" />
      </Link>
    );
  }
  if (notice.action === "settings") {
    return (
      <Link
        to={paths.settings}
        className="inline-flex shrink-0 items-center gap-0.5 text-xs font-semibold text-primary no-underline hover:underline"
      >
        <span>{t.goSettings}</span>
        <ArrowRight className="size-3" aria-hidden="true" />
      </Link>
    );
  }
  return null;
}

function QuickActionButton({
  icon: Icon,
  label,
  busyLabel,
  busy,
  spinIcon = false,
  highlighted = false,
  disabled,
  onClick,
}: {
  readonly icon: typeof RefreshCw;
  readonly label: string;
  readonly busyLabel: string;
  readonly busy: boolean;
  readonly spinIcon?: boolean;
  readonly highlighted?: boolean;
  readonly disabled: boolean;
  readonly onClick: () => void;
}) {
  return (
    <Button
      type="button"
      variant="outline"
      size="xs"
      disabled={disabled}
      onClick={onClick}
      className={cn(
        "rounded-md bg-surface/85 px-2.5 text-foreground/85 hover:bg-card hover:text-foreground",
        highlighted &&
          "border-status-warn/35 bg-status-warn/12 text-status-warn hover:border-status-warn/50 hover:bg-status-warn/18 hover:text-status-warn",
      )}
    >
      {busy && !spinIcon ? (
        <Spinner data-icon="inline-start" className="text-primary" />
      ) : (
        <Icon
          data-icon="inline-start"
          className={cn(
            highlighted ? "text-status-warn" : busy ? "text-primary" : "text-muted-foreground",
            busy && spinIcon && "animate-spin",
          )}
          aria-hidden="true"
        />
      )}
      <span>{busy ? busyLabel : label}</span>
    </Button>
  );
}

export function DeviceStatusCard({
  status,
  isPending,
  isError,
  errorMessage,
  warningCount,
  syncing,
  scanning,
  reindexing,
  restarting,
  onSync,
  onScan,
  onReindex,
  onRestart,
}: {
  readonly status: TacitStatus | undefined;
  readonly isPending: boolean;
  readonly isError: boolean;
  readonly errorMessage?: string;
  readonly warningCount: number;
  readonly syncing: boolean;
  readonly scanning: boolean;
  readonly reindexing: boolean;
  readonly restarting: boolean;
  readonly onSync: () => void;
  readonly onScan: () => void;
  readonly onReindex: () => void;
  readonly onRestart: () => void;
}) {
  const ctx = status?.context;
  const hasEmbedding = status?.embedding !== null && status?.embedding !== undefined;
  const vectorPct =
    ctx && hasEmbedding && ctx.totalChunks > 0 ? Math.round((ctx.embeddedChunks / ctx.totalChunks) * 100) : null;

  const notices = status ? collectHealthNotices(status, warningCount) : [];
  const health = status ? resolveHealth(status, warningCount) : null;
  const primaryNotice = notices[0] ?? null;
  const extraNoticesCount = Math.max(0, notices.length - 1);

  const contextRepo = status?.repos.find((r) => r.repo === "context");
  const rawRepo = status?.repos.find((r) => r.repo === "raw");
  const allLocalRepos =
    Boolean(status && status.repos.length > 0) &&
    (status?.repos.every((r) => r.state === "local" && r.ahead === 0 && !r.message) ?? false);

  const anyBusy = syncing || scanning || reindexing || restarting;

  return (
    <aside aria-label={t.title} className="panel-surface flex min-w-0 flex-col justify-between gap-3 rounded-2xl p-4">
      {isPending ? (
        <div className="flex flex-col gap-2.5">
          <Skeleton className="h-6 w-40 rounded-md" />
          <Skeleton className="h-4 w-56 rounded-md" />
          <Skeleton className="h-20 w-full rounded-xl" />
        </div>
      ) : isError ? (
        <Alert variant="destructive">
          <AlertTriangle />
          <AlertTitle>{copy.common.loadFailed(errorMessage ?? copy.common.empty)}</AlertTitle>
        </Alert>
      ) : status ? (
        <>
          {/* Two-column body: Left = Identity + Version + Runtime Telemetry + Quick Actions, Right = Vector Coverage Ring */}
          <div className="grid flex-1 grid-cols-1 items-center gap-4 sm:grid-cols-[minmax(0,1fr)_auto]">
            <div className="flex min-w-0 flex-col gap-3">
              {/* Identity + Version */}
              <div className="min-w-0">
                <div className="flex min-w-0 items-center gap-2">
                  {health && <StatusDot tone={health.tone} size="sm" />}
                  <h1 className="truncate text-[18px] leading-snug font-semibold tracking-[-0.02em] text-foreground">
                    {status.machine}
                  </h1>
                </div>
                <p className="mt-0.5 font-mono text-[11.5px] text-muted-foreground tabular-nums">v{status.version}</p>
              </div>

              {/* Runtime status: unified borderless telemetry rows */}
              <div className="flex flex-col gap-1.5 text-[12px]">
                <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
                  <span className="w-8 shrink-0 text-[11px] font-medium text-muted-foreground">{d.reposTitle}</span>
                  {allLocalRepos ? (
                    <TooltipHint content={d.repoLocalOnlyTip} side="bottom">
                      <span className="inline-flex items-center gap-1.5 text-muted-foreground">
                        <StatusDot tone="muted" size="sm" />
                        <span>{d.repoLocalOnly}</span>
                      </span>
                    </TooltipHint>
                  ) : (
                    [
                      { key: "context", repo: contextRepo },
                      { key: "raw", repo: rawRepo },
                    ].map(({ key, repo }) => {
                      const ahead = repo?.ahead ?? 0;
                      const tipParts = [repo?.message, ahead > 0 ? d.repoAheadTip(ahead) : null].filter(Boolean);

                      const item = (
                        <span key={key} className="inline-flex min-w-0 items-center gap-1.5">
                          <StatusDot tone={repoTone(repo?.state)} size="sm" />
                          <span className="font-mono text-[11.5px] text-muted-foreground">{key}</span>
                          <span
                            className={cn(
                              "text-[11.5px]",
                              repo?.state === "local" ? "text-muted-foreground/80" : "font-medium text-foreground/90",
                            )}
                          >
                            {repo ? (t.side.repoStates[repo.state] ?? repo.state) : copy.common.empty}
                          </span>
                          {ahead > 0 && (
                            <span className="font-mono text-[11px] font-semibold text-primary tabular-nums">
                              {d.repoAhead(ahead)}
                            </span>
                          )}
                        </span>
                      );

                      return tipParts.length > 0 ? (
                        <TooltipHint key={key} content={tipParts.join(" · ")} side="top">
                          {item}
                        </TooltipHint>
                      ) : (
                        item
                      );
                    })
                  )}
                </div>

                <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
                  <span className="w-8 shrink-0 text-[11px] font-medium text-muted-foreground">{d.modelsTitle}</span>
                  {[
                    {
                      key: "embedding",
                      label: d.modelEmbedding,
                      tipTitle: d.modelEmbeddingTipTitle,
                      tipDesc: d.modelEmbeddingTipDesc,
                      info: status.embedding,
                    },
                    {
                      key: "decision",
                      label: d.modelDecision,
                      tipTitle: d.modelDecisionTipTitle,
                      tipDesc: d.modelDecisionTipDesc,
                      info: status.decision,
                    },
                  ].map(({ key, label, tipTitle, tipDesc, info }) => (
                    <TooltipHint
                      key={key}
                      variant="card"
                      side="bottom"
                      content={
                        <div className="flex max-w-[260px] flex-col gap-1">
                          <span className="font-medium text-foreground">{tipTitle}</span>
                          <span className="leading-relaxed text-muted-foreground">{tipDesc}</span>
                          {info ? (
                            <span className="mt-0.5 truncate font-mono text-[11px] text-foreground/85">
                              {info.model} · {info.url}
                            </span>
                          ) : (
                            <span className="mt-0.5 text-[11px] text-muted-foreground/85">
                              {d.modelTipUnconfigured}
                            </span>
                          )}
                        </div>
                      }
                    >
                      <span className="inline-flex min-w-0 cursor-default items-center gap-1.5">
                        <StatusDot tone={info ? "ok" : "muted"} size="sm" />
                        <span className="text-[11.5px] text-muted-foreground">{label}</span>
                        <span
                          className={cn(
                            "max-w-[140px] truncate text-[11.5px]",
                            info ? "font-mono font-medium text-foreground/90" : "text-muted-foreground/80",
                          )}
                        >
                          {info?.model ?? d.modelUnconfigured}
                        </span>
                      </span>
                    </TooltipHint>
                  ))}
                </div>
              </div>

              {/* Service quick actions row between runtime telemetry and bottom notice bar */}
              <div role="group" aria-label={d.actionsGroupLabel} className="flex flex-wrap items-center gap-1.5 pt-0.5">
                <QuickActionButton
                  icon={RefreshCw}
                  label={sp.syncTitle}
                  busyLabel={t.syncing}
                  busy={syncing}
                  spinIcon
                  disabled={anyBusy}
                  onClick={onSync}
                />
                <QuickActionButton
                  icon={ScanSearch}
                  label={sp.scanTitle}
                  busyLabel={sp.scanningShort}
                  busy={scanning}
                  disabled={anyBusy}
                  onClick={onScan}
                />
                <QuickActionButton
                  icon={Database}
                  label={sp.reindexTitle}
                  busyLabel={sp.reindexingShort}
                  busy={reindexing}
                  disabled={anyBusy}
                  onClick={onReindex}
                />
                <QuickActionButton
                  icon={RotateCw}
                  label={sp.restartTitle}
                  busyLabel={sp.restartingShort}
                  busy={restarting}
                  spinIcon
                  highlighted={status.restartNeeded}
                  disabled={anyBusy}
                  onClick={onRestart}
                />
              </div>
            </div>

            {/* Right visual anchor: Vector Coverage Ring */}
            {ctx && (
              <div className="border-t border-border/60 pt-3 sm:border-t-0 sm:border-l sm:pt-0 sm:pl-5">
                <VectorCoverageRing
                  configured={hasEmbedding}
                  percent={vectorPct}
                  embedded={ctx.embeddedChunks}
                  total={ctx.totalChunks}
                />
              </div>
            )}
          </div>

          {/* Bottom full-width status / notifications strip */}
          {primaryNotice ? (
            <div
              className={cn(
                "flex items-center justify-between gap-2.5 rounded-xl border px-3 py-1.5 text-xs",
                primaryNotice.tone === "error"
                  ? "border-status-error/35 bg-status-error/8 text-foreground"
                  : "border-status-warn/35 bg-status-warn/9 text-foreground",
              )}
            >
              <div className="flex min-w-0 flex-1 items-center gap-2">
                <StatusDot tone={primaryNotice.tone} size="sm" />
                <span className="min-w-0 truncate font-medium">{primaryNotice.title}</span>
                {extraNoticesCount > 0 && (
                  <Popover>
                    <PopoverTrigger
                      aria-label={d.deviceNoticesMoreAria(extraNoticesCount)}
                      className="pressable shrink-0 rounded-md border border-border/75 bg-background/70 px-1.5 py-0.5 font-mono text-[10.5px] font-medium text-muted-foreground tabular-nums transition-colors hover:border-border hover:text-foreground focus-visible:outline-2 focus-visible:outline-ring"
                    >
                      {d.deviceNoticesMore(extraNoticesCount)}
                    </PopoverTrigger>
                    <PopoverContent
                      side="bottom"
                      align="start"
                      sideOffset={8}
                      initialFocus={false}
                      closeLabel={copy.common.close}
                      className="w-[340px]"
                    >
                      <PopoverHeader>
                        <PopoverTitle>{d.deviceNoticesTitle(notices.length)}</PopoverTitle>
                      </PopoverHeader>
                      <div className="mt-2.5 flex flex-col gap-2">
                        {notices.map((notice) => (
                          <div
                            key={notice.id}
                            className="flex items-center justify-between gap-2.5 rounded-lg border border-border/60 bg-surface/70 px-2.5 py-1.5 text-xs"
                          >
                            <div className="flex min-w-0 items-center gap-2">
                              <StatusDot tone={notice.tone} size="sm" />
                              <span className="min-w-0 truncate text-foreground">{notice.title}</span>
                            </div>
                            <NoticeAction
                              notice={notice}
                              restartNeeded={status.restartNeeded}
                              restarting={restarting}
                              onRestart={onRestart}
                            />
                          </div>
                        ))}
                      </div>
                    </PopoverContent>
                  </Popover>
                )}
              </div>

              <NoticeAction
                notice={primaryNotice}
                restartNeeded={status.restartNeeded}
                restarting={restarting}
                onRestart={onRestart}
              />
            </div>
          ) : (
            <div className="flex items-center justify-between gap-2 border-t border-border/60 px-0.5 pt-2.5 text-xs text-muted-foreground">
              <span className="inline-flex min-w-0 items-center gap-2">
                <StatusDot tone="ok" size="sm" />
                <span className="truncate">{d.deviceHealthyBar}</span>
              </span>
            </div>
          )}
        </>
      ) : null}
    </aside>
  );
}
