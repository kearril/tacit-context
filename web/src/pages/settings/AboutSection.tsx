import { AlertTriangle, Trash2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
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
import { CardHeader, InfoHint } from "./CardHeader";

const t = copy.about;

export function AboutSection() {
  const status = useStatus();
  const clearRawMutation = useClearRawMutation();
  const [clearDialogOpen, setClearDialogOpen] = useState(false);

  const files = status.data?.files;
  const contextRepoPath = status.data?.repos.find((r) => r.repo === "context")?.path;
  const rawRepoPath = status.data?.repos.find((r) => r.repo === "raw")?.path;
  const pathRows = files
    ? [
        { label: t.paths.config, desc: t.pathDescriptions.config, value: files.config },
        ...(contextRepoPath
          ? [{ label: t.paths.context, desc: t.pathDescriptions.context, value: contextRepoPath }]
          : []),
        ...(rawRepoPath ? [{ label: t.paths.raw, desc: t.pathDescriptions.raw, value: rawRepoPath }] : []),
        { label: t.paths.logs, desc: t.pathDescriptions.logs, value: files.logs },
      ]
    : [];

  return (
    <section className="flex flex-col gap-6">
      <CardHeader title={copy.settings.sections.about} description={copy.settings.descriptions.about} />

      {/* Current version (update check lives in the topbar version pill) */}
      <div className="flex items-center gap-2 border-b border-border/55 pb-5">
        <span className="text-[13.5px] font-medium text-foreground">{t.versionLabel}</span>
        <span className="inline-flex h-5 items-center rounded-full bg-surface px-2 font-mono text-[11.5px] font-medium text-foreground tabular-nums ring-1 ring-border/60">
          {status.data ? `v${status.data.version}` : status.isError ? "—" : "…"}
        </span>
        <InfoHint text={t.versionHint} />
      </div>

      {/* Data & file paths — full readable values without narrow-column clipping */}
      <div className="flex flex-col gap-3">
        <h3 className="text-[13px] font-semibold text-foreground">{t.pathsHeading}</h3>
        {status.isPending ? (
          <Skeleton className="h-32 w-full rounded-lg" />
        ) : status.isError ? (
          <Alert variant="destructive">
            <AlertTriangle />
            <AlertTitle className="flex items-center justify-between gap-2">
              <span>{copy.common.loadFailed(status.error.message)}</span>
              <Button type="button" variant="outline" size="xs" onClick={() => void status.refetch()}>
                {copy.common.retry}
              </Button>
            </AlertTitle>
          </Alert>
        ) : (
          <ul className="flex flex-col divide-y divide-border/45">
            {pathRows.map((row) => (
              <li key={row.label} className="flex items-center justify-between gap-3 py-3 first:pt-0 last:pb-0">
                <div className="flex min-w-0 flex-1 flex-col gap-0.5">
                  <div className="flex items-center gap-1.5">
                    <span className="font-mono text-[12.5px] font-medium text-foreground">{row.label}</span>
                    <InfoHint text={row.desc} />
                  </div>
                  <code className="font-mono text-xs leading-relaxed break-all text-muted-foreground">{row.value}</code>
                </div>
                <CopyButton
                  value={row.value}
                  label={t.copyPathAria(row.label)}
                  size="icon-sm"
                  variant="ghost"
                  className="shrink-0"
                />
              </li>
            ))}
          </ul>
        )}
      </div>

      {/* Danger zone: Clear all local raw sessions */}
      <div className="flex flex-col gap-3 border-t border-border/55 pt-6">
        <h3 className="text-[13px] font-semibold text-destructive">{t.dangerHeading}</h3>
        <div className="flex flex-wrap items-center justify-between gap-4 rounded-xl border border-destructive/20 bg-destructive/[0.04] px-4 py-3.5">
          <div className="flex min-w-0 flex-1 flex-col gap-1">
            <p className="text-[13.5px] font-medium text-foreground">{t.clearRaw}</p>
            <p className="text-[12.5px] leading-relaxed text-pretty text-muted-foreground">{t.clearRawDesc}</p>
          </div>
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
                  size="sm"
                  className="shrink-0"
                  disabled={clearRawMutation.isPending}
                >
                  {clearRawMutation.isPending ? (
                    <Spinner data-icon="inline-start" />
                  ) : (
                    <Trash2 data-icon="inline-start" />
                  )}
                  {t.clearRawAction}
                </Button>
              }
            />
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>{t.clearRawConfirmTitle}</AlertDialogTitle>
                <AlertDialogDescription>{t.clearRawConfirmBody}</AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel size="sm" disabled={clearRawMutation.isPending}>
                  {copy.common.cancel}
                </AlertDialogCancel>
                <AlertDialogAction
                  variant="destructive"
                  size="sm"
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
      </div>
    </section>
  );
}
