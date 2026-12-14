import { useMutation, useQueryClient } from "@tanstack/react-query";
import {
  CheckCircle2,
  Database,
  ExternalLink,
  FolderOpen,
  RefreshCw,
  RotateCw,
  ScanSearch,
  Trash2,
} from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { toast } from "sonner";
import { api, call } from "@/api/client";
import {
  queryKeys,
  restartAndWait,
  useClearRawMutation,
  useRawScanMutation,
  useReindexMutation,
  useStatus,
  useSyncMutation,
} from "@/api/queries";
import { CopyButton } from "@/components/CopyButton";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Separator } from "@/components/ui/separator";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { copy } from "@/copy";
import { isNewerVersion } from "@/lib/format";
import { PROJECT_URL } from "@/lib/routes";

const t = copy.about;

export function AboutSection() {
  const qc = useQueryClient();
  const status = useStatus();
  const syncMutation = useSyncMutation();
  const reindexMutation = useReindexMutation();
  const scanMutation = useRawScanMutation();
  const clearRawMutation = useClearRawMutation();

  const [restarting, setRestarting] = useState(false);
  const restartAbortRef = useRef<AbortController | null>(null);

  useEffect(() => () => restartAbortRef.current?.abort(), []);

  const updateCheck = useMutation({
    mutationFn: () => call(api.GET("/api/update-check", { params: { query: { refresh: true } } })),
    onSuccess: (release) => qc.setQueryData(queryKeys.updateCheck, release),
  });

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
        toast.error(copy.settings.restart.failed(err instanceof Error ? err.message : String(err)));
      }
    } finally {
      if (!controller.signal.aborted) {
        setRestarting(false);
      }
    }
  }

  const files = status.data?.files;
  const contextRepoPath = status.data?.repos.find((r) => r.repo === "context")?.path;
  const rawRepoPath = status.data?.repos.find((r) => r.repo === "raw")?.path;
  const pathRows = files
    ? [
        { label: t.paths.config, value: files.config },
        ...(contextRepoPath ? [{ label: t.paths.context, value: contextRepoPath }] : []),
        ...(rawRepoPath ? [{ label: t.paths.raw, value: rawRepoPath }] : []),
        { label: t.paths.logs, value: files.logs },
      ]
    : [];

  return (
    <div className="flex flex-col gap-7">
      <div className="flex flex-col gap-1">
        <p className="text-sm text-muted-foreground">
          {copy.brand} · {copy.tagline}
        </p>
      </div>

      {/* Version & update check */}
      <section className="flex flex-col gap-4">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="flex items-baseline gap-3">
            <span className="text-sm text-muted-foreground">{t.version}</span>
            <span className="font-mono text-base font-semibold tabular-nums">
              {status.data ? `v${status.data.version}` : "…"}
            </span>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <Button
              variant="outline"
              size="sm"
              className="pressable"
              disabled={updateCheck.isPending || !status.data}
              onClick={() => updateCheck.mutate()}
            >
              {updateCheck.isPending ? <Spinner data-icon="inline-start" /> : <RefreshCw data-icon="inline-start" />}
              {updateCheck.isPending ? t.checking : t.checkUpdate}
            </Button>
            <Button
              render={<a href={PROJECT_URL} target="_blank" rel="noreferrer" />}
              nativeButton={false}
              variant="ghost"
              size="sm"
            >
              {t.github}
              <ExternalLink data-icon="inline-end" />
            </Button>
          </div>
        </div>

        {updateCheck.isError && <p className="text-xs text-status-error">{t.checkFailed(updateCheck.error.message)}</p>}
        {updateCheck.isSuccess && status.data && (
          <div className="flex items-center gap-2 text-sm">
            {isNewerVersion(updateCheck.data.latestVersion, status.data.version) ? (
              <>
                <span className="text-status-warn">{t.newer(updateCheck.data.latestVersion ?? "")}</span>
                {updateCheck.data.releaseUrl && (
                  <a
                    href={updateCheck.data.releaseUrl}
                    target="_blank"
                    rel="noreferrer"
                    className="text-primary underline underline-offset-3"
                  >
                    {t.viewRelease}
                  </a>
                )}
              </>
            ) : (
              <span className="inline-flex items-center gap-1.5 text-status-ok">
                <CheckCircle2 className="size-4" aria-hidden="true" />
                {t.latest}
              </span>
            )}
          </div>
        )}
      </section>

      <Separator />

      {/* Data & file paths */}
      <section className="flex flex-col gap-3">
        <div className="flex items-center gap-2">
          <FolderOpen className="size-4 text-muted-foreground" aria-hidden="true" />
          <h2 className="text-[15px] font-semibold">{t.pathsHeading}</h2>
        </div>
        {status.isPending ? (
          <Skeleton className="h-28 w-full" />
        ) : (
          <ul className="divide-y divide-border rounded-xl border border-border bg-surface/50">
            {pathRows.map((row) => (
              <li key={row.label} className="flex items-center gap-3 px-3.5 py-2.5">
                <span className="w-24 shrink-0 font-mono text-xs text-muted-foreground">{row.label}</span>
                <code className="min-w-0 flex-1 truncate font-mono text-xs text-foreground">{row.value}</code>
                <CopyButton value={row.value} label={t.copyPathAria(row.label)} size="icon-sm" variant="ghost" />
              </li>
            ))}
          </ul>
        )}
      </section>

      <Separator />

      {/* Maintenance operations */}
      <section className="flex flex-col gap-4">
        <div className="flex flex-col gap-1">
          <h2 className="text-[15px] font-semibold">{t.opsHeading}</h2>
          <p className="text-xs text-muted-foreground">{t.opsDesc}</p>
        </div>
        <div className="flex flex-wrap items-center gap-2.5">
          <Button
            variant="outline"
            size="sm"
            className="pressable"
            disabled={syncMutation.isPending}
            onClick={() =>
              syncMutation.mutate("all", {
                onSuccess: () => toast.success(copy.overview.syncDone),
                onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
              })
            }
          >
            {syncMutation.isPending ? <Spinner data-icon="inline-start" /> : <RefreshCw data-icon="inline-start" />}
            {t.sync}
          </Button>

          <Button
            variant="outline"
            size="sm"
            className="pressable"
            disabled={reindexMutation.isPending}
            onClick={() =>
              reindexMutation.mutate(undefined, {
                onSuccess: (res) => toast.success(t.reindexDone(res.pages, res.transcripts)),
                onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
              })
            }
          >
            {reindexMutation.isPending ? <Spinner data-icon="inline-start" /> : <Database data-icon="inline-start" />}
            {t.reindex}
          </Button>

          <Button
            variant="outline"
            size="sm"
            className="pressable"
            disabled={scanMutation.isPending}
            onClick={() =>
              scanMutation.mutate(undefined, {
                onSuccess: (res) => {
                  const added = res.clients.reduce((sum, c) => sum + c.added, 0);
                  toast.success(copy.raw.scanDone(added));
                },
                onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
              })
            }
          >
            {scanMutation.isPending ? <Spinner data-icon="inline-start" /> : <ScanSearch data-icon="inline-start" />}
            {t.scanRaw}
          </Button>

          <Button
            variant="outline"
            size="sm"
            className="pressable"
            disabled={restarting || !status.data}
            onClick={() => void handleRestart()}
          >
            {restarting ? <Spinner data-icon="inline-start" /> : <RotateCw data-icon="inline-start" />}
            {t.restart}
          </Button>
        </div>
      </section>

      <Separator />

      {/* Danger zone: Clear raw with confirmation */}
      <section className="flex flex-col gap-3">
        <h2 className="text-[15px] font-semibold text-destructive">{t.dangerHeading}</h2>
        <div className="flex flex-wrap items-center justify-between gap-4 rounded-xl border border-destructive/30 bg-destructive/5 px-4 py-3.5">
          <div className="flex flex-col gap-0.5">
            <span className="text-sm font-medium">{t.clearRaw}</span>
            <span className="text-xs text-muted-foreground">{t.clearRawDesc}</span>
          </div>
          <AlertDialog>
            <AlertDialogTrigger
              render={
                <Button variant="destructive" size="sm" className="pressable" disabled={clearRawMutation.isPending}>
                  {clearRawMutation.isPending ? (
                    <Spinner data-icon="inline-start" />
                  ) : (
                    <Trash2 data-icon="inline-start" />
                  )}
                  {t.clearRaw}
                </Button>
              }
            />
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>{t.clearRawConfirmTitle}</AlertDialogTitle>
                <AlertDialogDescription>{t.clearRawConfirmBody}</AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>{copy.common.cancel}</AlertDialogCancel>
                <AlertDialogAction
                  variant="destructive"
                  onClick={() =>
                    clearRawMutation.mutate(undefined, {
                      onSuccess: (res) => toast.success(t.clearRawDone(res.removed)),
                      onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
                    })
                  }
                >
                  {t.clearRawConfirmAction}
                </AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        </div>
      </section>
    </div>
  );
}
