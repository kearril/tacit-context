import { AlertTriangle, ArrowDownUp, ArrowRight, Bell, Database, Power, RotateCw, ScanSearch } from "lucide-react";
import { useState } from "react";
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
import { formatDateTime, formatShortDate } from "@/lib/format";
import { collectHealthNotices, type HealthNotice, resolveHealth } from "@/lib/health";
import { paths } from "@/lib/routes";
import { cn } from "@/lib/utils";

type TacitStatus = components["schemas"]["TacitStatus"];

const t = copy.overview;
const sp = t.statusPill;
const d = t.dashboard;

function dailyTipIndex(count: number): number {
  if (count <= 0) return 0;
  const now = new Date();
  const yearStart = new Date(now.getFullYear(), 0, 0);
  const dayOfYear = Math.floor((now.getTime() - yearStart.getTime()) / 86_400_000);
  return ((dayOfYear % count) + count) % count;
}

function latestCapture(status: TacitStatus): { readonly label: string; readonly detail: string | null } {
  let latestMs = -1;
  let latestIso: string | null = null;
  for (const client of status.clients) {
    const iso = client.capture?.lastOkAt;
    if (!iso) continue;
    const ms = Date.parse(iso);
    if (!Number.isNaN(ms) && ms > latestMs) {
      latestMs = ms;
      latestIso = iso;
    }
  }
  if (!latestIso) return { label: d.runtimeNever, detail: null };
  const diffMinutes = Math.floor((Date.now() - latestMs) / 60_000);
  const label =
    diffMinutes < 1
      ? d.runtimeJustNow
      : diffMinutes < 60
        ? d.runtimeMinutesAgo(diffMinutes)
        : diffMinutes < 1440
          ? d.runtimeHoursAgo(Math.floor(diffMinutes / 60))
          : formatShortDate(latestIso);
  return { label, detail: formatDateTime(latestIso) };
}

function listenerDisplay(status: TacitStatus): {
  readonly title: string;
  readonly label: string;
  readonly detail: string;
} {
  const modeLabel = status.managed ? d.runtimeManaged : d.runtimeForeground;
  const portMatch = status.listener?.match(/:(\d+)$/);
  const title = status.listener ? d.runtimeListener : d.runtimeMode;
  const label = portMatch ? `:${portMatch[1]}` : (status.listener ?? modeLabel);
  const detail = [status.listener, modeLabel, `PID ${status.pid}`].filter(Boolean).join(" · ");
  return { title, label, detail };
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

function QuickActionIconButton({
  icon: Icon,
  label,
  busyLabel,
  busy,
  highlighted = false,
  disabled,
  onClick,
}: {
  readonly icon: typeof ArrowDownUp;
  readonly label: string;
  readonly busyLabel: string;
  readonly busy: boolean;
  readonly highlighted?: boolean;
  readonly disabled: boolean;
  readonly onClick: () => void;
}) {
  const currentLabel = busy ? busyLabel : label;
  return (
    <TooltipHint content={currentLabel} side="bottom">
      <Button
        type="button"
        variant="outline"
        size="icon-sm"
        aria-label={currentLabel}
        disabled={disabled}
        onClick={onClick}
        className={cn(
          "bg-surface/80 text-muted-foreground hover:bg-card hover:text-foreground",
          highlighted &&
            "border-status-warn/40 bg-status-warn/12 text-status-warn hover:border-status-warn/55 hover:bg-status-warn/18 hover:text-status-warn",
        )}
      >
        {busy ? (
          <Spinner className="text-primary" />
        ) : (
          <Icon className={cn(highlighted && "text-status-warn")} aria-hidden="true" />
        )}
      </Button>
    </TooltipHint>
  );
}

function ModelsTooltipContent({ status }: { readonly status: TacitStatus }) {
  const rows = [
    {
      key: "embedding",
      title: d.modelEmbeddingTipTitle,
      desc: d.modelEmbeddingTipDesc,
      unconfigured: d.modelEmbeddingTipUnconfigured,
      info: status.embedding,
    },
    {
      key: "decision",
      title: d.modelDecisionTipTitle,
      desc: d.modelDecisionTipDesc,
      unconfigured: d.modelDecisionTipUnconfigured,
      info: status.decision,
    },
  ];

  return (
    <div className="flex w-[264px] max-w-full min-w-0 flex-col gap-2">
      {rows.map((row, index) => (
        <div
          key={row.key}
          className={cn("flex min-w-0 flex-col gap-0.5", index > 0 && "border-t border-border/55 pt-2")}
        >
          <span className="inline-flex items-center gap-1.5 font-medium text-foreground">
            <StatusDot tone={row.info ? "ok" : "muted"} size="sm" />
            <span>{row.title}</span>
          </span>
          <span className="text-[11.5px] leading-relaxed text-muted-foreground">{row.desc}</span>
          {row.info ? (
            <span className="mt-0.5 truncate font-mono text-[11px] text-foreground/85">
              {row.info.model} · {row.info.url}
            </span>
          ) : (
            <span className="mt-0.5 text-[11px] leading-relaxed text-muted-foreground/85">{row.unconfigured}</span>
          )}
        </div>
      ))}
    </div>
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
  const [tipIndex, setTipIndex] = useState(() => dailyTipIndex(d.tips.length));
  const currentTip = d.tips[tipIndex % d.tips.length] ?? d.tips[0];

  const ctx = status?.context;
  const hasEmbedding = status?.embedding !== null && status?.embedding !== undefined;
  const vectorPct =
    ctx && hasEmbedding && ctx.totalChunks > 0 ? Math.round((ctx.embeddedChunks / ctx.totalChunks) * 100) : null;

  const notices = status ? collectHealthNotices(status, warningCount) : [];
  const health = status ? resolveHealth(status, warningCount) : null;
  const primaryNotice = notices[0] ?? null;
  const extraNoticesCount = Math.max(0, notices.length - 1);
  const captureInfo = status ? latestCapture(status) : null;
  const listenerInfo = status ? listenerDisplay(status) : null;
  const intervalLabel = status
    ? status.scanMinutes > 0
      ? d.runtimeEveryMinutes(status.scanMinutes)
      : d.runtimeManualOnly
    : "";
  const anyBusy = syncing || scanning || reindexing || restarting;

  return (
    <aside aria-label={t.title} className="panel-surface flex min-w-0 flex-col overflow-hidden rounded-2xl">
      {isPending ? (
        <div className="flex flex-1 flex-col justify-between gap-4 p-5">
          <div className="flex items-start justify-between gap-3">
            <div className="flex flex-col gap-2">
              <Skeleton className="h-6 w-40 rounded-md" />
              <Skeleton className="h-4 w-32 rounded-md" />
            </div>
            <Skeleton className="h-8 w-36 rounded-md" />
          </div>
          <Skeleton className="h-9 w-full rounded-md" />
          <Skeleton className="h-8 w-full rounded-xl" />
        </div>
      ) : isError ? (
        <div className="p-5">
          <Alert variant="destructive">
            <AlertTriangle />
            <AlertTitle>{copy.common.loadFailed(errorMessage ?? copy.common.empty)}</AlertTitle>
          </Alert>
        </div>
      ) : status ? (
        <div className="flex min-w-0 flex-1 flex-col sm:flex-row sm:items-stretch">
          {/* Left column: Identity + Icon Actions (top), Runtime Stats (middle), Tip + Notice stack (bottom) */}
          <div className="flex min-w-0 flex-1 flex-col justify-between gap-4 px-5 py-4">
            {/* Top group: Machine identity left, 4 icon buttons right */}
            <div className={cn("flex justify-between gap-3", status.description ? "items-start" : "items-center")}>
              <div className="min-w-0">
                <div className="flex min-w-0 items-center gap-2">
                  {health && <StatusDot tone={health.tone} size="sm" />}
                  <h1 className="truncate text-[20px] leading-tight font-semibold tracking-[-0.025em] text-foreground">
                    {status.machine}
                  </h1>
                </div>
                {status.description ? (
                  <p className="mt-1 truncate text-[12px] text-muted-foreground">{status.description}</p>
                ) : null}
              </div>

              <div
                role="group"
                aria-label={d.actionsGroupLabel}
                className={cn("flex shrink-0 items-center gap-1.5", status.description && "pt-0.5")}
              >
                <QuickActionIconButton
                  icon={ArrowDownUp}
                  label={sp.syncTitle}
                  busyLabel={t.syncing}
                  busy={syncing}
                  disabled={anyBusy}
                  onClick={onSync}
                />
                <QuickActionIconButton
                  icon={ScanSearch}
                  label={sp.scanTitle}
                  busyLabel={sp.scanningShort}
                  busy={scanning}
                  disabled={anyBusy}
                  onClick={onScan}
                />
                <QuickActionIconButton
                  icon={Database}
                  label={sp.reindexTitle}
                  busyLabel={sp.reindexingShort}
                  busy={reindexing}
                  disabled={anyBusy}
                  onClick={onReindex}
                />
                <QuickActionIconButton
                  icon={Power}
                  label={sp.restartTitle}
                  busyLabel={sp.restartingShort}
                  busy={restarting}
                  highlighted={status.restartNeeded}
                  disabled={anyBusy}
                  onClick={onRestart}
                />
              </div>
            </div>

            {/* Middle band: concise non-duplicated service runtime summary */}
            <dl className="grid grid-cols-3 gap-4 py-0.5">
              <div className="min-w-0">
                <dt className="text-[11px] font-medium text-muted-foreground">{d.runtimeLastScan}</dt>
                <dd className="mt-0.5 truncate text-[15px] leading-snug font-semibold tracking-[-0.015em] text-foreground tabular-nums">
                  {captureInfo?.detail ? (
                    <TooltipHint content={captureInfo.detail} side="bottom">
                      <span className="cursor-default">{captureInfo.label}</span>
                    </TooltipHint>
                  ) : (
                    captureInfo?.label
                  )}
                </dd>
              </div>
              <div className="min-w-0">
                <dt className="text-[11px] font-medium text-muted-foreground">{d.runtimeInterval}</dt>
                <dd className="mt-0.5 truncate text-[15px] leading-snug font-semibold tracking-[-0.015em] text-foreground tabular-nums">
                  {intervalLabel}
                </dd>
              </div>
              <div className="min-w-0">
                <dt className="text-[11px] font-medium text-muted-foreground">{listenerInfo?.title}</dt>
                <dd
                  className={cn(
                    "mt-0.5 truncate text-[15px] leading-snug font-semibold tracking-[-0.015em] text-foreground tabular-nums",
                    status.listener && "font-mono",
                  )}
                >
                  <TooltipHint content={listenerInfo?.detail} side="bottom">
                    <span className="cursor-default">{listenerInfo?.label}</span>
                  </TooltipHint>
                </dd>
              </div>
            </dl>

            {/* Bottom group: Tip strip tightly paired with status notice bar */}
            <div className="flex flex-col gap-2">
              <TooltipHint content={d.tipNext} side="top">
                <button
                  type="button"
                  aria-label={d.tipNext}
                  onClick={() => setTipIndex((prev) => (prev + 1) % d.tips.length)}
                  className="pressable group flex w-full items-stretch gap-3 rounded-xl bg-muted/50 px-3.5 py-2.5 text-left transition-colors hover:bg-muted/80 focus-visible:outline-2 focus-visible:outline-ring"
                >
                  <span
                    aria-hidden="true"
                    className="flex shrink-0 items-center text-muted-foreground transition-colors group-hover:text-foreground"
                  >
                    <Bell className="size-4" />
                  </span>
                  <span className="min-w-0 flex-1 text-[12.5px] leading-relaxed text-pretty text-foreground/78">
                    {currentTip}
                  </span>
                </button>
              </TooltipHint>

              {primaryNotice ? (
                <div
                  className={cn(
                    "flex items-center justify-between gap-2.5 rounded-xl px-3.5 py-2 text-xs",
                    primaryNotice.tone === "error"
                      ? "bg-status-error/10 text-foreground"
                      : "bg-status-warn/11 text-foreground",
                  )}
                >
                  <div className="flex min-w-0 flex-1 items-center gap-2">
                    <StatusDot tone={primaryNotice.tone} size="sm" />
                    <span className="min-w-0 truncate font-medium">{primaryNotice.title}</span>
                    {extraNoticesCount > 0 && (
                      <Popover>
                        <PopoverTrigger
                          aria-label={d.deviceNoticesMoreAria(extraNoticesCount)}
                          className="pressable shrink-0 rounded-md bg-background/75 px-1.5 py-0.5 font-mono text-[10.5px] font-medium text-muted-foreground tabular-nums transition-colors hover:bg-background hover:text-foreground focus-visible:outline-2 focus-visible:outline-ring"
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
                                className="flex items-center justify-between gap-2.5 rounded-lg bg-surface/80 px-2.5 py-1.5 text-xs"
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
                <div className="flex items-center gap-2 border-t border-border/55 px-0.5 pt-2.5 text-xs text-muted-foreground">
                  <StatusDot tone="ok" size="sm" />
                  <span className="truncate">{d.deviceHealthyBar}</span>
                </div>
              )}
            </div>
          </div>

          {/* Right column: Full-height Vector Coverage Ring with model details tooltip */}
          {ctx && (
            <TooltipHint variant="card" side="bottom" content={<ModelsTooltipContent status={status} />}>
              <div className="flex shrink-0 items-center justify-center border-t border-border/60 px-6 py-4 sm:w-[172px] sm:border-t-0 sm:border-l sm:px-5 sm:py-5">
                <VectorCoverageRing
                  configured={hasEmbedding}
                  percent={vectorPct}
                  embedded={ctx.embeddedChunks}
                  total={ctx.totalChunks}
                />
              </div>
            </TooltipHint>
          )}
        </div>
      ) : null}
    </aside>
  );
}
