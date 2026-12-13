import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, CheckCircle2, RotateCw } from "lucide-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { useLocation, useNavigate } from "react-router";
import { ApiError, api, call } from "@/api/client";
import { queryKeys, restartAndWait, useStatus, useTodayWarnings } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { Spinner } from "@/components/ui/spinner";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { copy } from "@/copy";
import { paths } from "@/lib/routes";
import { useTransientMessage } from "@/lib/use-transient-message";
import { ConfigSection } from "./ConfigSection";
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
  const navigate = useNavigate();
  const qc = useQueryClient();
  const tab = location.pathname.startsWith(paths.logs) ? "logs" : "config";
  useDocumentTitle(`${t.tabs[tab]} · ${t.title}`);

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
  const savedNotice = useTransientMessage();
  const restartAbortRef = useRef<AbortController | null>(null);
  const [restartState, setRestartState] = useState<{
    readonly running: boolean;
    readonly message: string | null;
    readonly error: boolean;
  }>({ running: false, message: null, error: false });

  useEffect(() => () => restartAbortRef.current?.abort(), []);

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

  const saveMutation = useMutation({
    mutationFn: () => {
      if (!doc) {
        return Promise.reject(new Error("Settings document unavailable"));
      }
      return call(
        api.PUT("/api/settings", {
          body: { hash: doc.hash, changes },
        }),
      );
    },
    onSuccess: async () => {
      setServerFieldProblems({});
      setServerOtherErrors([]);
      setConflict(false);
      await qc.refetchQueries({ queryKey: queryKeys.settings });
      setEdited(null);
      void qc.invalidateQueries({ queryKey: queryKeys.status });
      savedNotice.show(t.saveBar.saved);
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
    if (!status.data || restartState.running) {
      return;
    }
    restartAbortRef.current?.abort();
    const controller = new AbortController();
    restartAbortRef.current = controller;
    setRestartState({ running: true, message: t.restart.waiting, error: false });
    try {
      const outcome = await restartAndWait(status.data.generation, { signal: controller.signal });
      if (outcome.aborted) {
        return;
      }
      if (outcome.ok) {
        await Promise.all([
          qc.invalidateQueries({ queryKey: queryKeys.status }),
          qc.invalidateQueries({ queryKey: queryKeys.settings }),
        ]);
        setRestartState({ running: false, message: t.restart.done, error: false });
      } else {
        setRestartState({
          running: false,
          message: outcome.problem === "timeout" ? t.restart.timeout : t.restart.failed(outcome.problem ?? ""),
          error: true,
        });
      }
    } catch (err) {
      if (controller.signal.aborted) {
        return;
      }
      setRestartState({
        running: false,
        message: t.restart.failed(err instanceof Error ? err.message : String(err)),
        error: true,
      });
    }
  }

  const needsRestart = Boolean(doc?.restartNeeded || status.data?.restartNeeded);
  const warningCount = warnings.data?.count ?? 0;

  return (
    <div className="relative flex flex-1 flex-col overflow-hidden">
      <div className="flex-1 overflow-y-auto">
        <div className="mx-auto flex max-w-3xl flex-col gap-6 px-8 py-7">
          <header className="flex flex-wrap items-center justify-between gap-4">
            <h1 className="text-xl font-semibold tracking-[-0.02em]">{t.title}</h1>
            {savedNotice.message && (
              <span
                role="status"
                aria-live="polite"
                className="inline-flex items-center gap-1.5 text-xs text-status-ok"
              >
                <CheckCircle2 className="size-3.5" aria-hidden="true" />
                {savedNotice.message}
              </span>
            )}
          </header>

          {needsRestart && (
            <Alert>
              <AlertTriangle />
              <AlertTitle className="flex flex-wrap items-center justify-between gap-3">
                <span>{t.restart.banner}</span>
                <Button
                  size="xs"
                  variant="default"
                  disabled={restartState.running || !status.data}
                  onClick={() => void handleRestart()}
                >
                  {restartState.running ? <Spinner data-icon="inline-start" /> : <RotateCw data-icon="inline-start" />}
                  {restartState.running ? copy.overview.restarting : t.restart.action}
                </Button>
              </AlertTitle>
              {restartState.message && (
                <AlertDescription className={restartState.error ? "text-status-error" : undefined}>
                  {restartState.message}
                </AlertDescription>
              )}
            </Alert>
          )}

          {!needsRestart && restartState.message && (
            <Alert variant={restartState.error ? "destructive" : "default"}>
              {restartState.error ? <AlertTriangle /> : <CheckCircle2 />}
              <AlertTitle>{restartState.message}</AlertTitle>
            </Alert>
          )}

          <Tabs
            value={tab}
            onValueChange={(next) => {
              navigate(next === "logs" ? paths.logs : paths.settings);
            }}
          >
            <TabsList variant="line" className="border-b border-border pb-1">
              <TabsTrigger value="config">{t.tabs.config}</TabsTrigger>
              <TabsTrigger value="logs" className="gap-1.5">
                <span>{t.tabs.logs}</span>
                {warningCount > 0 && (
                  <span className="inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-status-warn/15 px-1 font-mono text-[11px] text-status-warn tabular-nums">
                    {warningCount}
                  </span>
                )}
              </TabsTrigger>
            </TabsList>

            <TabsContent value="config" className="pt-5">
              {settingsQuery.isPending ? (
                <div className="flex flex-col gap-4">
                  <Skeleton className="h-28 w-full" />
                  <Skeleton className="h-44 w-full" />
                </div>
              ) : settingsQuery.isError ? (
                <Alert variant="destructive">
                  <AlertTriangle />
                  <AlertTitle>{copy.common.loadFailed(settingsQuery.error.message)}</AlertTitle>
                </Alert>
              ) : doc && activeForm ? (
                <>
                  {conflict && (
                    <Alert variant="destructive" className="mb-5">
                      <AlertTriangle />
                      <AlertTitle className="flex flex-wrap items-center justify-between gap-2">
                        <span>{t.saveBar.conflictTitle}</span>
                        <Button size="xs" variant="outline" onClick={() => void handleReloadLatest()}>
                          {t.saveBar.reload}
                        </Button>
                      </AlertTitle>
                      <AlertDescription>{t.saveBar.conflictBody}</AlertDescription>
                    </Alert>
                  )}

                  {serverOtherErrors.length > 0 && (
                    <Alert variant="destructive" className="mb-5">
                      <AlertTriangle />
                      <AlertTitle>{t.saveBar.validationFailed}</AlertTitle>
                      <AlertDescription>
                        {serverOtherErrors.map((line, i) => (
                          <p key={i}>{line}</p>
                        ))}
                      </AlertDescription>
                    </Alert>
                  )}

                  <ConfigSection
                    document={doc}
                    form={activeForm}
                    problems={mergedProblems}
                    onChange={(nextForm) => {
                      setEdited({ base: doc, form: nextForm });
                      setServerFieldProblems({});
                      setServerOtherErrors([]);
                    }}
                  />
                </>
              ) : null}
            </TabsContent>

            <TabsContent value="logs" className="pt-5">
              <LogsSection />
            </TabsContent>
          </Tabs>
        </div>
      </div>

      {/* Floating save bar when config has unsaved changes */}
      {tab === "config" && dirtyCount > 0 && (
        <div
          role="region"
          aria-label={t.saveBar.regionLabel}
          className="float-bar-enter pointer-events-none absolute inset-x-0 bottom-5 flex justify-center px-6"
        >
          <div className="pointer-events-auto flex items-center gap-3 rounded-xl border border-border bg-popover/95 px-4 py-2.5 shadow-lg backdrop-blur-sm">
            <span className="text-[13px] font-medium tabular-nums">{t.saveBar.changes(dirtyCount)}</span>
            <Button
              type="button"
              variant="ghost"
              size="sm"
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
              className="pressable"
              disabled={hasProblems || saveMutation.isPending}
              onClick={() => saveMutation.mutate()}
            >
              {saveMutation.isPending && <Spinner data-icon="inline-start" />}
              {saveMutation.isPending ? t.saveBar.saving : copy.common.save}
            </Button>
          </div>
        </div>
      )}
    </div>
  );
}
