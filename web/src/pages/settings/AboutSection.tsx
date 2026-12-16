import { useMutation } from "@tanstack/react-query";
import { AlertTriangle, CheckCircle2, RefreshCw, Trash2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import { api, call } from "@/api/client";
import { useClearRawMutation, useStatus } from "@/api/queries";
import { CopyButton } from "@/components/CopyButton";
import { Alert, AlertTitle } from "@/components/ui/alert";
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
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { copy } from "@/copy";
import { isNewerVersion } from "@/lib/format";

const t = copy.about;

export function AboutSection() {
  const status = useStatus();
  const clearRawMutation = useClearRawMutation();
  const [clearDialogOpen, setClearDialogOpen] = useState(false);

  const updateCheck = useMutation({
    mutationFn: () => call(api.GET("/api/update-check", { params: { query: { refresh: true } } })),
  });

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
    <section className="jade-glass flex flex-col gap-5 rounded-[26px] p-6">
      {/* Header: version + update check */}
      <div className="flex flex-col gap-3">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="flex min-w-0 items-center gap-2">
            <h2 className="text-[15.5px] font-semibold tracking-[-0.015em] text-foreground">
              {copy.settings.sections.about}
            </h2>
            <span className="inline-flex h-5 items-center rounded-full bg-surface/80 px-2 font-mono text-[11.5px] font-medium text-foreground tabular-nums ring-1 ring-border/55">
              {status.data ? `v${status.data.version}` : status.isError ? "—" : "…"}
            </span>
          </div>
          <Button
            type="button"
            variant="outline"
            size="xs"
            className="pressable rounded-full px-3"
            disabled={updateCheck.isPending || !status.data}
            onClick={() => updateCheck.mutate()}
          >
            {updateCheck.isPending ? <Spinner data-icon="inline-start" /> : <RefreshCw data-icon="inline-start" />}
            {updateCheck.isPending ? t.checking : t.checkUpdate}
          </Button>
        </div>

        {updateCheck.isError && <p className="text-xs text-status-error">{t.checkFailed(updateCheck.error.message)}</p>}
        {updateCheck.isSuccess && status.data && (
          <div className="flex flex-wrap items-center gap-2 text-xs">
            {isNewerVersion(updateCheck.data.latestVersion, status.data.version) ? (
              <>
                <span className="font-medium text-status-warn">{t.newer(updateCheck.data.latestVersion ?? "")}</span>
                {updateCheck.data.releaseUrl && (
                  <a
                    href={updateCheck.data.releaseUrl}
                    target="_blank"
                    rel="noreferrer"
                    className="font-medium text-primary underline underline-offset-3"
                  >
                    {t.viewRelease}
                  </a>
                )}
              </>
            ) : (
              <span className="inline-flex items-center gap-1.5 text-status-ok">
                <CheckCircle2 className="size-3.5" aria-hidden="true" />
                {t.latest}
              </span>
            )}
          </div>
        )}
      </div>

      {/* Data & file paths */}
      <div className="flex flex-col gap-2">
        <h3 className="text-xs font-semibold text-muted-foreground">{t.pathsHeading}</h3>
        {status.isPending ? (
          <Skeleton className="h-24 w-full rounded-2xl" />
        ) : status.isError ? (
          <Alert variant="destructive" className="rounded-2xl">
            <AlertTriangle />
            <AlertTitle className="flex items-center justify-between gap-2">
              <span>{copy.common.loadFailed(status.error.message)}</span>
              <Button
                type="button"
                variant="outline"
                size="xs"
                className="rounded-full"
                onClick={() => void status.refetch()}
              >
                {copy.common.retry}
              </Button>
            </AlertTitle>
          </Alert>
        ) : (
          <ul className="flex flex-col gap-1">
            {pathRows.map((row) => (
              <li key={row.label} className="flex items-center gap-2.5 py-1">
                <span className="w-22 shrink-0 font-mono text-xs text-muted-foreground">{row.label}</span>
                <code className="min-w-0 flex-1 truncate font-mono text-xs text-foreground">{row.value}</code>
                <CopyButton value={row.value} label={t.copyPathAria(row.label)} size="icon-sm" variant="ghost" />
              </li>
            ))}
          </ul>
        )}
      </div>

      {/* Danger zone: Clear all local raw sessions */}
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-2xl bg-destructive/7 px-4 py-3">
        <span className="text-[13.5px] font-medium text-destructive">{t.clearRaw}</span>
        <AlertDialog
          open={clearDialogOpen}
          onOpenChange={(open) => {
            if (!open && clearRawMutation.isPending) {
              return;
            }
            setClearDialogOpen(open);
          }}
        >
          <AlertDialogTrigger
            render={
              <Button
                type="button"
                variant="destructive"
                size="xs"
                className="pressable shrink-0 rounded-full px-3.5"
                disabled={clearRawMutation.isPending}
              >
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
              <AlertDialogCancel className="rounded-full" disabled={clearRawMutation.isPending}>
                {copy.common.cancel}
              </AlertDialogCancel>
              <AlertDialogAction
                variant="destructive"
                className="pressable rounded-full"
                disabled={clearRawMutation.isPending}
                onClick={() =>
                  clearRawMutation.mutate(undefined, {
                    onSuccess: (res) => {
                      setClearDialogOpen(false);
                      toast.success(t.clearRawDone(res.removed));
                    },
                    onError: (err) => toast.error(err instanceof Error ? err.message : String(err)),
                  })
                }
              >
                {clearRawMutation.isPending && <Spinner data-icon="inline-start" />}
                {t.clearRawConfirmAction}
              </AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog>
      </div>
    </section>
  );
}
