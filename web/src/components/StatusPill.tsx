import { useQueryClient } from "@tanstack/react-query";
import { Database, RefreshCw, RotateCw, ScanSearch } from "lucide-react";
import { AnimatePresence } from "motion/react";
import * as m from "motion/react-m";
import { useEffect, useRef, useState } from "react";
import { useNavigate } from "react-router";
import { toast } from "sonner";
import {
  queryKeys,
  restartAndWait,
  useRawScanMutation,
  useReindexMutation,
  useStatus,
  useSyncMutation,
  useTodayWarnings,
} from "@/api/queries";
import { copy } from "@/copy";
import { resolveHealth } from "@/lib/health";
import { JELLY_SPRING, LIQUID_SPRING } from "@/lib/motion";
import { paths } from "@/lib/routes";
import { cn } from "@/lib/utils";

const t = copy.overview;
const sp = t.statusPill;

export function StatusPill() {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const status = useStatus();
  const warnings = useTodayWarnings();
  const syncMutation = useSyncMutation();
  const scanMutation = useRawScanMutation();
  const reindexMutation = useReindexMutation();

  const [expanded, setExpanded] = useState(false);
  const [pinned, setPinned] = useState(false);
  const [restarting, setRestarting] = useState(false);

  const anchorRef = useRef<HTMLDivElement>(null);
  const openTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const closeTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const restartAbortRef = useRef<AbortController | null>(null);

  useEffect(() => {
    return () => {
      if (openTimerRef.current) clearTimeout(openTimerRef.current);
      if (closeTimerRef.current) clearTimeout(closeTimerRef.current);
      restartAbortRef.current?.abort();
    };
  }, []);

  useEffect(() => {
    if (!pinned) return;
    function onPointerDown(event: PointerEvent) {
      if (anchorRef.current && !anchorRef.current.contains(event.target as Node)) {
        setPinned(false);
        setExpanded(false);
      }
    }
    function onKeyDown(event: KeyboardEvent) {
      if (event.key === "Escape") {
        setPinned(false);
        setExpanded(false);
      }
    }
    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    return () => {
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [pinned]);

  const warningCount = warnings.data?.count ?? 0;
  const health = status.data ? resolveHealth(status.data, warningCount) : null;

  const busyLabel = syncMutation.isPending
    ? t.syncing
    : scanMutation.isPending
      ? sp.scanningShort
      : reindexMutation.isPending
        ? sp.reindexingShort
        : restarting
          ? sp.restartingShort
          : null;
  const anyBusy = busyLabel !== null;

  const dotTone = anyBusy ? "busy" : status.isError ? "error" : (health?.tone ?? "ok");
  const pillLabel = busyLabel ?? (status.isError ? copy.common.empty : (health?.shortLabel ?? copy.common.loading));
  const showAlert = Boolean(health && health.tone !== "ok");
  const needsRestart = Boolean(status.data?.restartNeeded);

  function handleMouseEnter() {
    if (closeTimerRef.current) clearTimeout(closeTimerRef.current);
    if (expanded) return;
    openTimerRef.current = setTimeout(() => setExpanded(true), 110);
  }

  function handleMouseLeave() {
    if (openTimerRef.current) clearTimeout(openTimerRef.current);
    if (pinned) return;
    closeTimerRef.current = setTimeout(() => setExpanded(false), 200);
  }

  function handleHeaderClick() {
    if (!expanded) {
      setExpanded(true);
      setPinned(true);
      return;
    }
    const nextPinned = !pinned;
    setPinned(nextPinned);
    if (!nextPinned) {
      setExpanded(false);
    }
  }

  function closeAndGo(to: string) {
    setPinned(false);
    setExpanded(false);
    void navigate(to);
  }

  function handleSync() {
    syncMutation.mutate("all", {
      onSuccess: () => toast.success(t.syncDone),
      onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
    });
  }

  function handleScan() {
    scanMutation.mutate(undefined, {
      onSuccess: (res) => {
        const added = res.clients.reduce((sum, c) => sum + c.added, 0);
        toast.success(copy.raw.scanDone(added));
      },
      onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
    });
  }

  function handleReindex() {
    reindexMutation.mutate(undefined, {
      onSuccess: (result) => toast.success(copy.about.reindexDone(result.pages, result.transcripts)),
      onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
    });
  }

  async function handleRestart() {
    if (!status.data || restarting) return;
    restartAbortRef.current?.abort();
    const controller = new AbortController();
    restartAbortRef.current = controller;
    setRestarting(true);
    try {
      const outcome = await restartAndWait(status.data.generation, { signal: controller.signal });
      if (outcome.aborted) return;
      if (outcome.ok) {
        await qc.invalidateQueries({ queryKey: queryKeys.status });
        toast.success(copy.settings.restart.done);
      } else {
        toast.error(
          outcome.problem === "timeout"
            ? copy.settings.restart.timeout
            : copy.settings.restart.failed(outcome.problem ?? ""),
        );
      }
    } catch (err) {
      if (!controller.signal.aborted) {
        toast.error(err instanceof Error ? err.message : String(err));
      }
    } finally {
      if (!controller.signal.aborted) {
        setRestarting(false);
      }
    }
  }

  const contextRepo = status.data?.repos.find((r) => r.repo === "context");
  const rawRepo = status.data?.repos.find((r) => r.repo === "raw");
  const repoOk = (state?: string) => state !== "paused" && state !== "offline";

  return (
    <div
      ref={anchorRef}
      onMouseEnter={handleMouseEnter}
      onMouseLeave={handleMouseLeave}
      className="relative flex h-9 min-w-[104px] items-center justify-end"
    >
      <m.section
        layout
        transition={LIQUID_SPRING}
        aria-label={sp.regionLabel}
        style={{ borderRadius: expanded ? 22 : 999 }}
        className={cn(
          "jade-glass-strong absolute top-0 right-0 z-50 origin-top-right overflow-hidden",
          expanded ? "w-[308px]" : "w-auto",
        )}
      >
        <div className="flex h-9 items-center justify-between gap-2 px-3">
          <button
            type="button"
            aria-expanded={expanded}
            onClick={handleHeaderClick}
            className="flex min-w-0 flex-1 items-center gap-2 text-left select-none"
          >
            {dotTone === "busy" ? (
              <span
                aria-hidden="true"
                className="size-2.5 shrink-0 animate-spin rounded-full border-2 border-primary/25 border-t-primary"
              />
            ) : (
              <span
                aria-hidden="true"
                className={cn(
                  "status-pulse relative size-2 shrink-0 rounded-full",
                  dotTone === "ok" && "bg-status-ok text-status-ok",
                  dotTone === "warn" && "bg-status-warn text-status-warn",
                  dotTone === "error" && "bg-status-error text-status-error",
                )}
              />
            )}
            <span className="truncate text-[13px] font-semibold tracking-[-0.01em] text-foreground">{pillLabel}</span>
          </button>

          {expanded && (
            <button
              type="button"
              onClick={handleHeaderClick}
              className="shrink-0 rounded-full bg-muted/70 px-2 py-0.5 text-[11px] font-medium text-muted-foreground transition-colors hover:bg-muted hover:text-foreground"
            >
              {pinned ? sp.pinned : sp.pin}
            </button>
          )}
        </div>

        <AnimatePresence initial={false}>
          {expanded && (
            <m.div
              key="status-panel-body"
              initial={{ opacity: 0, y: -6 }}
              animate={{ opacity: 1, y: 0 }}
              exit={{ opacity: 0, y: -6 }}
              transition={{ duration: 0.18 }}
              className="flex flex-col gap-2.5 px-3 pt-0.5 pb-3"
            >
              {/* Realtime pulse rows: repos + models */}
              <div className="flex flex-col gap-2 rounded-2xl border border-border/70 bg-background/45 px-3 py-2.5 text-xs">
                <div className="flex items-center justify-between gap-2">
                  <span className="font-medium text-muted-foreground">{sp.reposLabel}</span>
                  <div className="flex items-center gap-1.5">
                    <StatusBean
                      label="Context"
                      ok={repoOk(contextRepo?.state)}
                      title={
                        contextRepo
                          ? `${t.side.repoNames.context} ${t.side.repoStates[contextRepo.state] ?? contextRepo.state}`
                          : undefined
                      }
                    />
                    <StatusBean
                      label="Raw"
                      ok={repoOk(rawRepo?.state)}
                      title={
                        rawRepo
                          ? `${t.side.repoNames.raw} ${t.side.repoStates[rawRepo.state] ?? rawRepo.state}`
                          : undefined
                      }
                    />
                  </div>
                </div>

                <div className="flex items-center justify-between gap-2">
                  <span className="font-medium text-muted-foreground">{sp.modelsLabel}</span>
                  <div className="flex items-center gap-1.5">
                    <StatusBean
                      label="Embed"
                      ok={Boolean(status.data?.embedding)}
                      title={status.data?.embedding?.model ?? sp.modelMissingShort}
                      onClick={!status.data?.embedding ? () => closeAndGo(paths.settings) : undefined}
                    />
                    <StatusBean
                      label="Decision"
                      ok={Boolean(status.data?.decision)}
                      title={status.data?.decision?.model ?? sp.modelMissingShort}
                      onClick={!status.data?.decision ? () => closeAndGo(paths.settings) : undefined}
                    />
                  </div>
                </div>
              </div>

              {/* On-demand alert strip (hidden when healthy) */}
              {showAlert && health && (
                <div
                  className={cn(
                    "flex items-center justify-between gap-2 rounded-xl px-3 py-2 text-xs font-medium",
                    health.tone === "error"
                      ? "bg-status-error/14 text-foreground"
                      : "bg-status-warn/16 text-foreground",
                  )}
                >
                  <span className="min-w-0 truncate">{health.title}</span>
                  {health.action === "logs" && (
                    <button
                      type="button"
                      onClick={() => closeAndGo(paths.logs)}
                      className="shrink-0 font-semibold text-primary underline underline-offset-3"
                    >
                      {t.goLogs}
                    </button>
                  )}
                  {health.action === "settings" && (
                    <button
                      type="button"
                      onClick={() => closeAndGo(paths.settings)}
                      className="shrink-0 font-semibold text-primary underline underline-offset-3"
                    >
                      {t.goSettings}
                    </button>
                  )}
                </div>
              )}

              {/* 2x2 non-destructive quick action buttons */}
              <div className="grid grid-cols-2 gap-2">
                <QuickActionBtn
                  icon={RefreshCw}
                  title={sp.syncTitle}
                  subtitle={sp.syncSub}
                  spinning={syncMutation.isPending}
                  disabled={anyBusy}
                  onClick={handleSync}
                />
                <QuickActionBtn
                  icon={ScanSearch}
                  title={sp.scanTitle}
                  subtitle={sp.scanSub}
                  spinning={scanMutation.isPending}
                  disabled={anyBusy}
                  onClick={handleScan}
                />
                <QuickActionBtn
                  icon={Database}
                  title={sp.reindexTitle}
                  subtitle={sp.reindexSub}
                  spinning={reindexMutation.isPending}
                  disabled={anyBusy}
                  onClick={handleReindex}
                />
                <QuickActionBtn
                  icon={RotateCw}
                  title={sp.restartTitle}
                  subtitle={sp.restartSub}
                  spinning={restarting}
                  highlighted={needsRestart}
                  disabled={anyBusy || !status.data}
                  onClick={() => void handleRestart()}
                />
              </div>
            </m.div>
          )}
        </AnimatePresence>
      </m.section>
    </div>
  );
}

function StatusBean({
  label,
  ok,
  title,
  onClick,
}: {
  readonly label: string;
  readonly ok: boolean;
  readonly title?: string;
  readonly onClick?: () => void;
}) {
  const content = (
    <>
      <span aria-hidden="true" className={cn("size-1.5 rounded-full", ok ? "bg-status-ok" : "bg-status-warn")} />
      <span>{label}</span>
    </>
  );
  const className = cn(
    "inline-flex items-center gap-1.5 rounded-full bg-muted/75 px-2 py-0.5 text-[11px] font-medium text-foreground",
    onClick && "transition-colors hover:bg-muted",
  );
  if (onClick) {
    return (
      <button type="button" title={title} onClick={onClick} className={className}>
        {content}
      </button>
    );
  }
  return (
    <span title={title} className={className}>
      {content}
    </span>
  );
}

function QuickActionBtn({
  icon: Icon,
  title,
  subtitle,
  spinning,
  highlighted = false,
  disabled,
  onClick,
}: {
  readonly icon: typeof RefreshCw;
  readonly title: string;
  readonly subtitle: string;
  readonly spinning: boolean;
  readonly highlighted?: boolean;
  readonly disabled: boolean;
  readonly onClick: () => void;
}) {
  return (
    <m.button
      type="button"
      disabled={disabled}
      onClick={onClick}
      whileHover={disabled ? undefined : { y: -1, scale: 1.02 }}
      whileTap={disabled ? undefined : { scale: 0.94 }}
      transition={JELLY_SPRING}
      className={cn(
        "flex h-11 items-center gap-2.5 rounded-2xl border px-3 text-left transition-colors disabled:opacity-55",
        highlighted
          ? "border-status-warn/45 bg-status-warn/16 hover:bg-status-warn/22"
          : "border-border/75 bg-background/50 hover:border-border hover:bg-card/85",
      )}
    >
      <Icon
        className={cn("size-4 shrink-0", highlighted ? "text-status-warn" : "text-primary", spinning && "animate-spin")}
        aria-hidden="true"
      />
      <span className="min-w-0 leading-tight">
        <span className="block truncate text-[12.5px] font-semibold text-foreground">{title}</span>
        <span className="block truncate text-[10.5px] text-muted-foreground">{subtitle}</span>
      </span>
    </m.button>
  );
}
