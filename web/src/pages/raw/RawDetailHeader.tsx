import { Folder, Trash2, Wrench } from "lucide-react";
import type { components } from "@/api/schema";
import { ClientIcon } from "@/components/ClientIcon";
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
import { Spinner } from "@/components/ui/spinner";
import { TooltipHint } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { formatClock, formatDateTime } from "@/lib/format";
import { cn } from "@/lib/utils";

type RawItem = components["schemas"]["RawItem"];

const t = copy.raw;

export function RawDetailHeader({
  loadedId,
  detailTitle,
  detailSession,
  detailCwd,
  loadedLines,
  totalLines,
  totalToolCalls,
  allToolGroupsOpen,
  onToggleAllTools,
  isStaleSession,
  localMachine,
  canDeleteDetail,
  isDeleteDialogOpen,
  onDeleteDialogOpenChange,
  onDeleteSession,
  isDeleting,
}: {
  readonly loadedId: string | null;
  readonly detailTitle: string;
  readonly detailSession: RawItem | null;
  readonly detailCwd: string | null;
  readonly loadedLines: number;
  readonly totalLines: number;
  readonly totalToolCalls: number;
  readonly allToolGroupsOpen: boolean;
  readonly onToggleAllTools: () => void;
  readonly isStaleSession: boolean;
  readonly localMachine: string | null;
  readonly canDeleteDetail: boolean;
  readonly isDeleteDialogOpen: boolean;
  readonly onDeleteDialogOpenChange: (open: boolean) => void;
  readonly onDeleteSession: () => void;
  readonly isDeleting: boolean;
}) {
  const deleteControl = loadedId ? (
    canDeleteDetail ? (
      <AlertDialog open={isDeleteDialogOpen} onOpenChange={onDeleteDialogOpenChange}>
        <AlertDialogTrigger
          render={
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="text-muted-foreground hover:border-destructive/45 hover:bg-destructive/10 hover:text-destructive"
              disabled={isDeleting || isStaleSession}
            >
              {isDeleting ? <Spinner data-icon="inline-start" /> : <Trash2 data-icon="inline-start" />}
              {t.deleteSession}
            </Button>
          }
        />
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t.deleteConfirmTitle}</AlertDialogTitle>
            <AlertDialogDescription>{t.deleteConfirmBody(detailTitle)}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel size="sm" disabled={isDeleting}>
              {copy.common.cancel}
            </AlertDialogCancel>
            <AlertDialogAction variant="destructive" size="sm" disabled={isDeleting} onClick={onDeleteSession}>
              {isDeleting && <Spinner data-icon="inline-start" />}
              {t.deleteConfirmAction}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    ) : (
      <TooltipHint content={localMachine ? t.deleteOnlyLocal(localMachine) : null} side="bottom">
        <span
          tabIndex={localMachine ? 0 : undefined}
          className="inline-flex rounded-md focus-visible:outline-2 focus-visible:outline-ring"
        >
          <Button type="button" variant="outline" size="sm" disabled>
            <Trash2 data-icon="inline-start" />
            {t.deleteSession}
          </Button>
        </span>
      </TooltipHint>
    )
  ) : null;

  return (
    <header className="flex flex-col gap-3 border-b border-border/55 pb-5">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <h1 className="min-w-[min(100%,14rem)] flex-1 text-xl font-semibold tracking-[-0.02em] text-foreground">
          {detailTitle}
        </h1>
        <div className="flex max-w-full min-w-0 flex-wrap items-center gap-2">
          {totalToolCalls > 0 && (
            <Button
              type="button"
              variant="outline"
              size="sm"
              aria-expanded={allToolGroupsOpen}
              onClick={onToggleAllTools}
              className={cn("pressable rounded-full", allToolGroupsOpen && "jade-pill-active text-foreground")}
            >
              <Wrench data-icon="inline-start" />
              {allToolGroupsOpen ? t.collapseTools(totalToolCalls) : t.expandTools(totalToolCalls)}
            </Button>
          )}
          {loadedId && !isStaleSession && (
            <CopyButton
              value={loadedId}
              label={t.copyId}
              variant="outline"
              size="sm"
              showText
              className="rounded-full"
            />
          )}
          {deleteControl}
        </div>
      </div>

      <div className="flex flex-wrap items-center gap-x-2 gap-y-1.5 text-xs text-muted-foreground">
        {detailSession && (
          <span className="inline-flex items-center gap-1.5 text-foreground/85">
            <ClientIcon client={detailSession.client} className="size-3.5" />
            <span>{clientDisplayName(detailSession.client)}</span>
            <span aria-hidden="true" className="text-muted-foreground/55">
              ·
            </span>
            <span className="font-mono text-muted-foreground">{detailSession.machine}</span>
          </span>
        )}
        {detailCwd && (
          <>
            {detailSession && (
              <span aria-hidden="true" className="text-muted-foreground/55">
                ·
              </span>
            )}
            <span className="inline-flex min-w-0 items-center gap-1 font-mono">
              <Folder className="size-3 shrink-0" aria-hidden="true" />
              <span className="truncate">{detailCwd}</span>
            </span>
          </>
        )}
        {detailSession?.started && (
          <>
            {(detailSession || detailCwd) && (
              <span aria-hidden="true" className="text-muted-foreground/55">
                ·
              </span>
            )}
            <span className="font-mono tabular-nums">
              {formatDateTime(detailSession.started)}
              {detailSession.ended ? ` — ${formatClock(detailSession.ended)}` : ""}
            </span>
          </>
        )}
        {(detailSession || detailCwd) && (
          <span aria-hidden="true" className="text-muted-foreground/55">
            ·
          </span>
        )}
        <span className="font-mono tabular-nums">{t.showing(loadedLines, totalLines)}</span>
      </div>
    </header>
  );
}
