import { ArrowRight } from "lucide-react";
import { useMemo } from "react";
import { Link, useNavigate } from "react-router";
import type { components } from "@/api/schema";
import { ClientIcon } from "@/components/ClientIcon";
import { StatusDot } from "@/components/StatusIndicator";
import { Skeleton } from "@/components/ui/skeleton";
import { TooltipHint } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { formatDateTime } from "@/lib/format";
import { paths } from "@/lib/routes";
import { cn } from "@/lib/utils";

type ClientStatus = components["schemas"]["ClientStatus"];
type RawItem = components["schemas"]["RawItem"];

const t = copy.overview;
const d = t.dashboard;

export function ConnectedClientsCard({
  clients,
  sessions,
  scanMinutes,
  isPending,
}: {
  readonly clients: readonly ClientStatus[];
  readonly sessions: readonly RawItem[];
  readonly scanMinutes: number;
  readonly isPending: boolean;
}) {
  const navigate = useNavigate();

  const sessionCounts = useMemo(() => {
    const map = new Map<string, number>();
    for (const s of sessions) {
      map.set(s.client, (map.get(s.client) ?? 0) + 1);
    }
    return map;
  }, [sessions]);

  const activeCount = clients.filter((c) => c.injected || c.captured).length;

  if (isPending) {
    return <Skeleton className="h-[104px] w-full rounded-2xl" />;
  }

  return (
    <section aria-label={t.side.clients} className="panel-surface flex min-w-0 flex-col gap-3 rounded-2xl p-4">
      {clients.length === 0 ? (
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="flex min-w-0 flex-wrap items-baseline gap-x-2.5 gap-y-0.5">
            <h2 className="text-[14px] font-semibold tracking-[-0.015em] text-foreground">{t.side.clients}</h2>
            <p className="text-xs text-muted-foreground">{d.clientsEmptyHint}</p>
          </div>
          <Link
            to={`${paths.settings}#clients`}
            className="pressable inline-flex shrink-0 items-center gap-1 rounded-lg border border-border/75 bg-surface/80 px-2.5 py-1 text-xs font-medium text-foreground no-underline transition-colors hover:border-border hover:bg-muted/75"
          >
            <span>{d.configureClients}</span>
            <ArrowRight className="size-3" aria-hidden="true" />
          </Link>
        </div>
      ) : (
        <>
          <div className="flex items-center justify-between gap-2">
            <div className="flex items-baseline gap-2">
              <h2 className="text-[14px] font-semibold tracking-[-0.015em] text-foreground">{t.side.clients}</h2>
              <span className="font-mono text-[11px] text-muted-foreground tabular-nums">
                {d.clientsActiveCount(activeCount, clients.length)}
              </span>
            </div>
            <Link
              to={`${paths.settings}#clients`}
              className="inline-flex items-center gap-0.5 text-[11.5px] font-medium text-muted-foreground no-underline transition-colors hover:text-foreground"
            >
              <span>{d.manageClients}</span>
              <ArrowRight className="size-3" aria-hidden="true" />
            </Link>
          </div>

          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2 lg:grid-cols-4">
            {clients.map((client) => {
              const capture = client.capture ?? null;
              const captureError = capture?.lastError ?? null;
              const hasCaptureError = Boolean(captureError);
              const count = sessionCounts.get(client.name) ?? 0;

              const state =
                client.injected && client.captured
                  ? "full"
                  : client.injected
                    ? "injected"
                    : client.captured
                      ? "captured"
                      : "idle";

              const dotTone = hasCaptureError
                ? "error"
                : state === "full"
                  ? "ok"
                  : state === "injected"
                    ? "info"
                    : state === "captured"
                      ? "warn"
                      : "muted";

              const statusText = hasCaptureError
                ? captureError
                : state === "full"
                  ? d.clientsStateFull
                  : state === "injected"
                    ? d.clientsStateInjected
                    : state === "captured"
                      ? d.clientsStateCaptured
                      : d.clientsStateIdle;

              const target = hasCaptureError
                ? `${paths.settings}#logs`
                : client.captured || count > 0
                  ? `${paths.raw}?client=${encodeURIComponent(client.name)}`
                  : `${paths.settings}#clients`;

              const tip = (
                <div className="flex w-[264px] max-w-full min-w-0 flex-col gap-2">
                  {/* Inject explanation + current state */}
                  <div className="flex min-w-0 flex-col gap-0.5">
                    <div className="flex items-center justify-between gap-3">
                      <span className="inline-flex items-center gap-1.5 font-medium text-foreground">
                        <StatusDot tone={client.injected ? "ok" : "muted"} size="sm" />
                        <span>{d.clientsTipInjectLabel}</span>
                      </span>
                      <span
                        className={cn(
                          "shrink-0 text-[11px] font-medium",
                          client.injected ? "text-foreground/85" : "text-muted-foreground",
                        )}
                      >
                        {client.injected ? d.clientsTipInjectOn : d.clientsTipInjectOff}
                      </span>
                    </div>
                    <p className="text-[11.5px] leading-relaxed text-muted-foreground">{d.clientsTipInjectDesc}</p>
                    {client.contextFile && (
                      <span className="block max-w-full truncate font-mono text-[10.5px] text-muted-foreground/85">
                        {client.contextFile}
                      </span>
                    )}
                  </div>

                  {/* Capture explanation + current state */}
                  <div className="flex min-w-0 flex-col gap-0.5 border-t border-border/55 pt-2">
                    <div className="flex items-center justify-between gap-3">
                      <span className="inline-flex items-center gap-1.5 font-medium text-foreground">
                        <StatusDot tone={hasCaptureError ? "error" : client.captured ? "ok" : "muted"} size="sm" />
                        <span>{d.clientsTipCaptureLabel}</span>
                      </span>
                      <span
                        className={cn(
                          "shrink-0 text-[11px] font-medium",
                          hasCaptureError
                            ? "text-status-error"
                            : client.captured
                              ? "text-foreground/85"
                              : "text-muted-foreground",
                        )}
                      >
                        {hasCaptureError
                          ? d.clientsTipCaptureError
                          : client.captured
                            ? d.clientsTipCaptureOn
                            : d.clientsTipCaptureOff}
                      </span>
                    </div>
                    <p className="text-[11.5px] leading-relaxed text-muted-foreground">{d.clientsTipCaptureDesc}</p>
                    {client.captured && (
                      <div className="mt-0.5 flex flex-col gap-0.5 text-[11px] text-muted-foreground/90">
                        {captureError ? (
                          <>
                            {capture?.lastRunAt && (
                              <span>{d.clientCaptureFailedAt(formatDateTime(capture.lastRunAt))}</span>
                            )}
                            {capture?.lastOkAt && (
                              <span>{d.clientCaptureLastOk(formatDateTime(capture.lastOkAt))}</span>
                            )}
                            <span className="mt-0.5 font-mono text-[10.5px] break-all text-status-error">
                              {d.clientCaptureError(captureError)}
                            </span>
                            <span className="mt-0.5 font-medium text-primary">{d.clientCaptureClickLogs}</span>
                          </>
                        ) : capture?.lastOkAt ? (
                          <>
                            <span>{d.clientCaptureLastOk(formatDateTime(capture.lastOkAt))}</span>
                            <span>
                              {capture.lastCapturedAt
                                ? d.clientCaptureLastNew(formatDateTime(capture.lastCapturedAt))
                                : d.clientCaptureNoNew}
                            </span>
                            {scanMinutes === 0 && <span>{d.clientCaptureAutoOff}</span>}
                          </>
                        ) : (
                          <span>{scanMinutes === 0 ? d.clientCaptureAutoOff : d.clientCapturePending}</span>
                        )}
                      </div>
                    )}
                  </div>
                </div>
              );

              return (
                <TooltipHint key={client.name} content={tip} variant="card" side="bottom">
                  <button
                    type="button"
                    onClick={() => void navigate(target)}
                    className={cn(
                      "pressable group flex min-w-0 items-center gap-3 rounded-xl border border-border/45 bg-surface/65 px-3 py-2.5 text-left transition-colors hover:border-border/80 hover:bg-muted/75 focus-visible:outline-2 focus-visible:outline-ring dark:bg-white/[0.025] dark:hover:bg-white/[0.055]",
                      hasCaptureError &&
                        "border-status-error/35 bg-status-error/7 hover:border-status-error/55 hover:bg-status-error/11 dark:bg-status-error/10 dark:hover:bg-status-error/15",
                      state === "idle" && "opacity-65",
                    )}
                  >
                    {/* Left: full-height client brand icon */}
                    <ClientIcon client={client.name} className="size-7 shrink-0" />

                    {/* Right: two rows (title + status) */}
                    <div className="flex min-w-0 flex-1 flex-col gap-0.5">
                      <div className="flex items-center justify-between gap-2">
                        <span className="truncate text-[13px] leading-snug font-semibold text-foreground transition-colors group-hover:text-primary">
                          {clientDisplayName(client.name)}
                        </span>
                        <span className="flex shrink-0 items-center gap-1.5">
                          {hasCaptureError ? (
                            <span className="text-[11px] font-medium text-status-error">{d.clientsStateError}</span>
                          ) : count > 0 ? (
                            <span className="font-mono text-[11px] text-muted-foreground tabular-nums">
                              {d.clientsSessionsCount(count)}
                            </span>
                          ) : null}
                          <StatusDot tone={dotTone} size="sm" />
                        </span>
                      </div>

                      <p
                        className={cn(
                          "truncate text-[11.5px] leading-snug",
                          hasCaptureError ? "font-mono text-status-error/90" : "text-muted-foreground",
                        )}
                      >
                        {statusText}
                      </p>
                    </div>
                  </button>
                </TooltipHint>
              );
            })}
          </div>
        </>
      )}
    </section>
  );
}
