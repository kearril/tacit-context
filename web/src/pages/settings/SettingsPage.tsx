import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, CheckCircle2, RotateCw } from "lucide-react";
import { useEffect, useMemo, useState } from "react";
import { useBlocker, useLocation } from "react-router";
import { toast } from "sonner";
import { ApiError, api, call } from "@/api/client";
import { queryKeys, useServiceRestart, useStatus, useTodayWarnings } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { StatusDot } from "@/components/StatusIndicator";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { ScrollArea } from "@/components/ui/scroll-area";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { copy } from "@/copy";
import { prefersReducedMotion } from "@/lib/theme";
import { AboutSection } from "./AboutSection";
import { BehaviorCard, ClientsCard, IdentityCard, ModelsCard } from "./ConfigCards";
import {
  changeCount,
  changesOf,
  formOf,
  type Problems,
  problemsOf,
  rebaseForm,
  serverProblems,
  type SettingsDocument,
  type SettingsForm,
} from "./draft";
import { LogsSection } from "./LogsSection";

const t = copy.settings;

export function SettingsPage() {
  const location = useLocation();
  const qc = useQueryClient();
  useDocumentTitle(t.title);

  const status = useStatus();
  const warnings = useTodayWarnings();
  const settingsQuery = useQuery({
    queryKey: queryKeys.settings,
    queryFn: () => call(api.GET("/api/settings")),
    staleTime: 15_000,
  });

  const [edited, setEdited] = useState<{ readonly base: SettingsDocument; readonly form: SettingsForm } | null>(null);
  const [serverFieldProblems, setServerFieldProblems] = useState<Problems>({});
  const [serverOtherErrors, setServerOtherErrors] = useState<readonly string[]>([]);
  const [conflict, setConflict] = useState(false);
  const { restarting, restart } = useServiceRestart();
  const [restartState, setRestartState] = useState<{
    readonly message: string | null;
    readonly error: boolean;
  }>({ message: null, error: false });

  useEffect(() => {
    if (location.hash === "#logs" && !settingsQuery.isPending) {
      document
        .getElementById("logs")
        ?.scrollIntoView({ behavior: prefersReducedMotion() ? "auto" : "smooth", block: "start" });
    }
  }, [location.hash, location.key, settingsQuery.isPending]);

  const doc = settingsQuery.data ?? null;
  const activeForm = useMemo(() => {
    if (!doc) {
      return null;
    }
    if (!edited) {
      return formOf(doc);
    }
    if (edited.base.hash === doc.hash) {
      return edited.form;
    }
    return rebaseForm(edited.base, edited.form, doc);
  }, [doc, edited]);

  const changes = useMemo(() => (doc && activeForm ? changesOf(doc, activeForm) : {}), [doc, activeForm]);
  const dirtyCount = useMemo(() => changeCount(changes), [changes]);
  const clientProblems = useMemo(() => (activeForm ? problemsOf(activeForm) : {}), [activeForm]);
  const mergedProblems = useMemo<Problems>(
    () => ({ ...serverFieldProblems, ...clientProblems }),
    [serverFieldProblems, clientProblems],
  );
  const hasProblems = Object.keys(clientProblems).length > 0;

  useEffect(() => {
    if (dirtyCount === 0) {
      return;
    }
    const onBeforeUnload = (event: BeforeUnloadEvent) => {
      event.preventDefault();
    };
    window.addEventListener("beforeunload", onBeforeUnload);
    return () => window.removeEventListener("beforeunload", onBeforeUnload);
  }, [dirtyCount]);

  // beforeunload only covers reloads and leaving the site; in-app links unmount the page without it.
  const blocker = useBlocker(
    ({ currentLocation, nextLocation }) => dirtyCount > 0 && currentLocation.pathname !== nextLocation.pathname,
  );

  const saveMutation = useMutation({
    mutationFn: (payload: {
      readonly hash: string;
      readonly changes: ReturnType<typeof changesOf>;
      readonly form: SettingsForm;
    }) =>
      call(
        api.PUT("/api/settings", {
          body: { hash: payload.hash, changes: payload.changes },
        }),
      ),
    onSuccess: async (_res, payload) => {
      setServerFieldProblems({});
      setServerOtherErrors([]);
      setConflict(false);
      await qc.refetchQueries({ queryKey: queryKeys.settings });
      // Keep any edits typed while the save request was in flight instead of silently discarding them.
      setEdited((current) => (current?.form === payload.form ? null : current));
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      toast.success(t.saveBar.saved);
    },
    onError: (err) => {
      if (err instanceof ApiError && err.code === "ConfigChanged") {
        setConflict(true);
        return;
      }
      if (err instanceof ApiError && err.message) {
        const parsed = serverProblems(err.message);
        setServerFieldProblems(parsed.fields);
        setServerOtherErrors(parsed.other);
      } else {
        setServerOtherErrors([err instanceof Error ? err.message : String(err)]);
      }
    },
  });

  async function handleReloadLatest() {
    setConflict(false);
    setServerFieldProblems({});
    setServerOtherErrors([]);
    await settingsQuery.refetch();
  }

  async function handleRestart() {
    if (!status.data || restarting) {
      return;
    }
    setRestartState({ message: t.restart.waiting, error: false });
    const result = await restart(status.data.generation);
    if (result.aborted) {
      setRestartState({ message: null, error: false });
      return;
    }
    setRestartState({ message: result.message, error: !result.ok });
  }

  function handleFormChange(nextForm: SettingsForm) {
    if (!doc) {
      return;
    }
    setEdited({ base: doc, form: nextForm });
    setServerFieldProblems({});
    setServerOtherErrors([]);
  }

  const needsRestart = Boolean(doc?.restartNeeded || status.data?.restartNeeded);
  const warningCount = warnings.data?.count ?? 0;

  return (
    <div className="relative flex min-h-0 flex-1 flex-col overflow-hidden">
      <ScrollArea className="min-h-0 flex-1">
        <div className="mx-auto flex w-full max-w-[1280px] flex-col gap-4 px-5 pt-2 pb-28">
          {needsRestart && (
            <div className="jade-glass flex flex-wrap items-center justify-between gap-3 rounded-2xl px-5 py-3.5">
              <div className="flex min-w-0 items-center gap-2.5">
                <StatusDot tone="warn" size="md" pulse />
                <div className="min-w-0">
                  <p className="text-sm font-medium text-foreground">{t.restart.banner}</p>
                  {restartState.message && (
                    <p
                      className={
                        restartState.error ? "mt-0.5 text-xs text-status-error" : "mt-0.5 text-xs text-muted-foreground"
                      }
                    >
                      {restartState.message}
                    </p>
                  )}
                </div>
              </div>
              <Button
                type="button"
                size="sm"
                variant="default"
                className="pressable shrink-0 rounded-full px-4"
                disabled={restarting || !status.data}
                onClick={() => void handleRestart()}
              >
                {restarting ? <Spinner data-icon="inline-start" /> : <RotateCw data-icon="inline-start" />}
                {restarting ? copy.overview.restarting : t.restart.action}
              </Button>
            </div>
          )}

          {!needsRestart && restartState.message && (
            <Alert variant={restartState.error ? "destructive" : "default"} className="jade-glass rounded-2xl">
              {restartState.error ? <AlertTriangle /> : <CheckCircle2 />}
              <AlertTitle>{restartState.message}</AlertTitle>
            </Alert>
          )}

          {conflict && (
            <Alert variant="destructive" className="jade-glass rounded-2xl">
              <AlertTriangle />
              <AlertTitle className="flex flex-wrap items-center justify-between gap-2">
                <span>{t.saveBar.conflictTitle}</span>
                <Button
                  type="button"
                  size="xs"
                  variant="outline"
                  className="pressable rounded-full px-3"
                  onClick={() => void handleReloadLatest()}
                >
                  {t.saveBar.reload}
                </Button>
              </AlertTitle>
              <AlertDescription>{t.saveBar.conflictBody}</AlertDescription>
            </Alert>
          )}

          {serverOtherErrors.length > 0 && (
            <Alert variant="destructive" className="jade-glass rounded-2xl">
              <AlertTriangle />
              <AlertTitle>{t.saveBar.validationFailed}</AlertTitle>
              <AlertDescription>
                {serverOtherErrors.map((line, i) => (
                  <p key={i}>{line}</p>
                ))}
              </AlertDescription>
            </Alert>
          )}

          {settingsQuery.isError && (
            <Alert variant="destructive" className="jade-glass rounded-2xl">
              <AlertTriangle />
              <AlertTitle className="flex items-center justify-between gap-2">
                <span>{copy.common.loadFailed(settingsQuery.error.message)}</span>
                <Button
                  type="button"
                  size="xs"
                  variant="outline"
                  className="pressable rounded-full px-3"
                  onClick={() => void settingsQuery.refetch()}
                >
                  {copy.common.retry}
                </Button>
              </AlertTitle>
              <AlertDescription>{t.saveBar.loadHint}</AlertDescription>
            </Alert>
          )}

          {/* Asymmetric 2-column Bento layout: left wide column (~58%) for models, clients & logs; right column (~42%) for identity, behavior & about */}
          <div className="grid grid-cols-1 items-start gap-4 lg:grid-cols-[minmax(0,1.35fr)_minmax(0,1fr)]">
            <div className="flex min-w-0 flex-col gap-4">
              {settingsQuery.isPending ? (
                <>
                  <Skeleton className="h-80 w-full rounded-[26px]" />
                  <Skeleton className="h-52 w-full rounded-[26px]" />
                </>
              ) : doc && activeForm ? (
                <>
                  <ModelsCard document={doc} form={activeForm} problems={mergedProblems} onChange={handleFormChange} />
                  <ClientsCard document={doc} form={activeForm} problems={mergedProblems} onChange={handleFormChange} />
                </>
              ) : null}
              <LogsSection warningCount={warningCount} />
            </div>

            <div className="flex min-w-0 flex-col gap-4">
              {settingsQuery.isPending ? (
                <>
                  <Skeleton className="h-60 w-full rounded-[26px]" />
                  <Skeleton className="h-52 w-full rounded-[26px]" />
                </>
              ) : doc && activeForm ? (
                <>
                  <IdentityCard
                    document={doc}
                    form={activeForm}
                    problems={mergedProblems}
                    onChange={handleFormChange}
                  />
                  <BehaviorCard form={activeForm} problems={mergedProblems} onChange={handleFormChange} />
                </>
              ) : null}
              <AboutSection />
            </div>
          </div>
        </div>
      </ScrollArea>

      {/* Floating jade save capsule when config has unsaved changes */}
      {dirtyCount > 0 && (
        <div
          role="region"
          aria-label={t.saveBar.regionLabel}
          className="float-bar-enter pointer-events-none absolute inset-x-0 bottom-5 z-30 flex justify-center px-6"
        >
          <div className="jade-glass-strong pointer-events-auto flex items-center gap-3 rounded-full py-2 pr-2.5 pl-4">
            <StatusDot tone={hasProblems ? "error" : "warn"} size="sm" pulse={!hasProblems} />
            <span className="text-[13px] font-medium tabular-nums">{t.saveBar.changes(dirtyCount)}</span>
            <Button
              type="button"
              variant="ghost"
              size="sm"
              className="rounded-full"
              disabled={saveMutation.isPending}
              onClick={() => {
                setEdited(null);
                setServerFieldProblems({});
                setServerOtherErrors([]);
                setConflict(false);
              }}
            >
              {copy.common.discard}
            </Button>
            <Button
              type="button"
              variant="default"
              size="sm"
              className="pressable rounded-full px-4"
              disabled={hasProblems || saveMutation.isPending || !doc || !activeForm}
              onClick={() => {
                if (doc && activeForm) {
                  saveMutation.mutate({ hash: doc.hash, changes, form: activeForm });
                }
              }}
            >
              {saveMutation.isPending && <Spinner data-icon="inline-start" />}
              {saveMutation.isPending ? t.saveBar.saving : copy.common.save}
            </Button>
          </div>
        </div>
      )}

      <AlertDialog
        open={blocker.state === "blocked"}
        onOpenChange={(open) => {
          if (!open && blocker.state === "blocked") {
            blocker.reset();
          }
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t.saveBar.leaveTitle}</AlertDialogTitle>
            <AlertDialogDescription>{t.saveBar.leaveBody(dirtyCount)}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel className="rounded-full">{t.saveBar.stay}</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              className="pressable rounded-full"
              onClick={() => blocker.proceed?.()}
            >
              {t.saveBar.leave}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}
