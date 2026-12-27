import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  AlertTriangle,
  CheckCircle2,
  Cpu,
  HardDrive,
  type LucideIcon,
  Plug,
  RotateCw,
  ScrollText,
  Server,
  SlidersHorizontal,
} from "lucide-react";
import * as m from "motion/react-m";
import { useEffect, useMemo, useRef, useState } from "react";
import { useBlocker, useLocation, useNavigate } from "react-router";
import { toast } from "sonner";
import { ApiError, api, call } from "@/api/client";
import { queryKeys, useServiceRestart, useStatus, useTodayWarnings } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { DetailSwap } from "@/components/DetailSwap";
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
import { NAV_PILL_SPRING } from "@/lib/motion";
import { cn } from "@/lib/utils";
import { AboutSection } from "./AboutSection";
import { BehaviorCard } from "./BehaviorCard";
import { ClientsCard } from "./ClientsCard";
import {
  changeCount,
  changesOf,
  formOf,
  type Problems,
  problemsOf,
  rebaseForm,
  serverProblems,
  type SettingsChanges,
  type SettingsDocument,
  type SettingsForm,
} from "./draft";
import { IdentityCard } from "./IdentityCard";
import { LogsSection } from "./LogsSection";
import { ModelsCard } from "./ModelsCard";

const t = copy.settings;

type SectionId = "identity" | "models" | "clients" | "behavior" | "logs" | "about";

interface NavItem {
  readonly id: SectionId;
  readonly label: string;
  readonly icon: LucideIcon;
}

const CONFIG_ITEMS: readonly NavItem[] = [
  { id: "identity", label: t.sections.identity, icon: Server },
  { id: "models", label: t.sections.models, icon: Cpu },
  { id: "clients", label: t.sections.clients, icon: Plug },
  { id: "behavior", label: t.sections.behavior, icon: SlidersHorizontal },
];

const DIAGNOSTIC_ITEMS: readonly NavItem[] = [
  { id: "logs", label: t.sections.logs, icon: ScrollText },
  { id: "about", label: t.sections.about, icon: HardDrive },
];

const ALL_ITEMS: readonly NavItem[] = [...CONFIG_ITEMS, ...DIAGNOSTIC_ITEMS];

function sectionFromHash(hash: string): SectionId | null {
  const key = hash.replace(/^#/, "");
  return ALL_ITEMS.some((item) => item.id === key) ? (key as SectionId) : null;
}

function sectionOfKey(key: string): SectionId | null {
  if (key === "description" || key.startsWith("allowedHosts")) return "identity";
  if (key.startsWith("embedding") || key.startsWith("decision")) return "models";
  if (key.startsWith("clients")) return "clients";
  if (
    key === "pullMinutes" ||
    key === "scanMinutes" ||
    key === "idleMinutes" ||
    key === "topK" ||
    key === "abstainThreshold"
  ) {
    return "behavior";
  }
  return null;
}

function dirtySectionsOf(changes: SettingsChanges): ReadonlySet<SectionId> {
  const set = new Set<SectionId>();
  for (const key of Object.keys(changes)) {
    const section = sectionOfKey(key);
    if (section) set.add(section);
  }
  return set;
}

function errorSectionsOf(problems: Problems): ReadonlySet<SectionId> {
  const set = new Set<SectionId>();
  for (const key of Object.keys(problems)) {
    const section = sectionOfKey(key);
    if (section) set.add(section);
  }
  return set;
}

export function SettingsPage() {
  const location = useLocation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  useDocumentTitle(t.title);

  const initialSection = sectionFromHash(location.hash) ?? "identity";
  const [activeSection, setActiveSection] = useState<SectionId>(initialSection);
  const contentViewportRef = useRef<HTMLDivElement>(null);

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
    const target = sectionFromHash(location.hash);
    if (target) {
      setActiveSection(target);
    } else if (location.hash === "") {
      setActiveSection("identity");
    }
  }, [location.hash, location.key]);

  useEffect(() => {
    if (contentViewportRef.current) {
      contentViewportRef.current.scrollTop = 0;
    }
  }, [activeSection]);

  function selectSection(id: SectionId) {
    setActiveSection(id);
    if (location.hash !== `#${id}`) {
      void navigate({ pathname: location.pathname, search: location.search, hash: `#${id}` }, { replace: true });
    }
  }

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
  const dirtySections = useMemo(() => dirtySectionsOf(changes), [changes]);
  const errorSections = useMemo(() => errorSectionsOf(mergedProblems), [mergedProblems]);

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

  function renderNavButton(item: NavItem) {
    const active = activeSection === item.id;
    const isDirty = dirtySections.has(item.id);
    const hasError = errorSections.has(item.id);
    const Icon = item.icon;

    return (
      <button
        key={item.id}
        type="button"
        aria-current={active ? "page" : undefined}
        onClick={() => selectSection(item.id)}
        className={cn(
          "relative flex h-8 shrink-0 items-center gap-2 rounded-xl px-3 text-[13.5px] whitespace-nowrap transition-colors focus-visible:outline-2 focus-visible:outline-ring lg:h-9 lg:w-full",
          active ? "font-semibold text-foreground" : "font-medium text-muted-foreground hover:text-foreground",
        )}
      >
        {active && (
          <m.span
            layoutId="settings-nav-pill"
            transition={NAV_PILL_SPRING}
            aria-hidden="true"
            className="jade-pill-active pointer-events-none absolute inset-0 rounded-xl"
          />
        )}
        <span className="relative z-10 flex min-w-0 items-center gap-2 lg:flex-1">
          <Icon className="size-4 shrink-0 opacity-80" aria-hidden="true" />
          <span className="truncate">{item.label}</span>
          {hasError ? (
            <span className="sr-only">{t.navErrorSuffix}</span>
          ) : isDirty ? (
            <span className="sr-only">{t.navDirtySuffix}</span>
          ) : null}
        </span>
        {(hasError || isDirty || (item.id === "logs" && warningCount > 0)) && (
          <span className="relative z-10 flex shrink-0 items-center gap-1.5">
            {hasError ? <StatusDot tone="error" size="sm" /> : isDirty ? <StatusDot tone="warn" size="sm" /> : null}
            {item.id === "logs" && warningCount > 0 && (
              <span
                aria-label={copy.nav.todayWarningsAria(warningCount)}
                className="inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-status-warn/18 px-1 font-mono text-[10.5px] font-semibold text-status-warn tabular-nums"
              >
                {warningCount}
              </span>
            )}
          </span>
        )}
      </button>
    );
  }

  function renderActiveSection() {
    if (activeSection === "logs") {
      return <LogsSection warningCount={warningCount} />;
    }
    if (activeSection === "about") {
      return <AboutSection />;
    }
    if (settingsQuery.isPending) {
      return (
        <div className="flex flex-col gap-5">
          <div className="flex flex-col gap-2 border-b border-border/55 pb-4">
            <Skeleton className="h-6 w-36 rounded-md" />
            <Skeleton className="h-4 w-2/3 rounded-md" />
          </div>
          <Skeleton className="h-24 w-full rounded-xl" />
          <Skeleton className="h-32 w-full rounded-xl" />
        </div>
      );
    }
    if (!doc || !activeForm) {
      return null;
    }
    switch (activeSection) {
      case "identity":
        return <IdentityCard document={doc} form={activeForm} problems={mergedProblems} onChange={handleFormChange} />;
      case "models":
        return <ModelsCard document={doc} form={activeForm} problems={mergedProblems} onChange={handleFormChange} />;
      case "clients":
        return <ClientsCard document={doc} form={activeForm} problems={mergedProblems} onChange={handleFormChange} />;
      case "behavior":
        return <BehaviorCard document={doc} form={activeForm} problems={mergedProblems} onChange={handleFormChange} />;
    }
  }

  return (
    <div className="relative flex min-h-0 flex-1 flex-col overflow-hidden">
      <div className="mx-auto flex min-h-0 w-full max-w-[1080px] flex-1 flex-col gap-3 px-3 pt-1.5 pb-2 md:px-5 md:pt-2 md:pb-4 lg:flex-row lg:items-stretch lg:gap-7">
        {/* Single responsive nav: horizontal pill bar on narrow screens, bare sticky sidebar on desktop */}
        <aside className="shrink-0 lg:w-52 lg:pt-3">
          <nav
            aria-label={t.navLabel}
            className="flex flex-row gap-1 overflow-x-auto pb-1 lg:flex-col lg:gap-5 lg:overflow-visible lg:pb-0"
          >
            <div className="flex shrink-0 flex-row gap-1 lg:flex-col">
              <p className="hidden px-3 pb-1 text-xs font-medium text-muted-foreground/85 lg:block">
                {t.groups.config}
              </p>
              {CONFIG_ITEMS.map((item) => renderNavButton(item))}
            </div>
            <div className="flex shrink-0 flex-row gap-1 border-l border-border/55 pl-2 lg:flex-col lg:border-t lg:border-l-0 lg:pt-4 lg:pl-0">
              <p className="hidden px-3 pb-1 text-xs font-medium text-muted-foreground/85 lg:block">
                {t.groups.diagnostics}
              </p>
              {DIAGNOSTIC_ITEMS.map((item) => renderNavButton(item))}
            </div>
          </nav>
        </aside>

        {/* Right single solid matte panel with single-layer scrolling */}
        <section className="panel-surface relative flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden rounded-2xl">
          <ScrollArea viewportRef={contentViewportRef} className="min-h-0 flex-1">
            <div className="flex flex-col gap-5 px-4 pt-5 pb-24 sm:px-8 sm:pt-8">
              {needsRestart && (
                <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-status-warn/30 bg-status-warn/[0.08] px-4 py-3">
                  <div className="flex min-w-0 items-center gap-2.5">
                    <StatusDot tone="warn" size="md" pulse />
                    <div className="min-w-0">
                      <p className="text-[13.5px] font-medium text-foreground">{t.restart.banner}</p>
                      {restartState.message && (
                        <p
                          className={
                            restartState.error
                              ? "mt-0.5 text-xs text-status-error"
                              : "mt-0.5 text-xs text-muted-foreground"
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
                    className="shrink-0"
                    disabled={restarting || !status.data}
                    onClick={() => void handleRestart()}
                  >
                    {restarting ? <Spinner data-icon="inline-start" /> : <RotateCw data-icon="inline-start" />}
                    {restarting ? copy.overview.restarting : t.restart.action}
                  </Button>
                </div>
              )}

              {!needsRestart && restartState.message && (
                <Alert variant={restartState.error ? "destructive" : "default"}>
                  {restartState.error ? <AlertTriangle /> : <CheckCircle2 />}
                  <AlertTitle>{restartState.message}</AlertTitle>
                </Alert>
              )}

              {conflict && (
                <Alert variant="destructive">
                  <AlertTriangle />
                  <AlertTitle className="flex flex-wrap items-center justify-between gap-2">
                    <span>{t.saveBar.conflictTitle}</span>
                    <Button type="button" size="xs" variant="outline" onClick={() => void handleReloadLatest()}>
                      {t.saveBar.reload}
                    </Button>
                  </AlertTitle>
                  <AlertDescription>{t.saveBar.conflictBody}</AlertDescription>
                </Alert>
              )}

              {serverOtherErrors.length > 0 && (
                <Alert variant="destructive">
                  <AlertTriangle />
                  <AlertTitle>{t.saveBar.validationFailed}</AlertTitle>
                  <AlertDescription>
                    {serverOtherErrors.map((line, i) => (
                      <p key={i}>{line}</p>
                    ))}
                  </AlertDescription>
                </Alert>
              )}

              {settingsQuery.isError && activeSection !== "logs" && activeSection !== "about" && (
                <Alert variant="destructive">
                  <AlertTriangle />
                  <AlertTitle className="flex items-center justify-between gap-2">
                    <span>{copy.common.loadFailed(settingsQuery.error.message)}</span>
                    <Button type="button" size="xs" variant="outline" onClick={() => void settingsQuery.refetch()}>
                      {copy.common.retry}
                    </Button>
                  </AlertTitle>
                  <AlertDescription>{t.saveBar.loadHint}</AlertDescription>
                </Alert>
              )}

              <DetailSwap swapKey={activeSection}>{renderActiveSection()}</DetailSwap>
            </div>
          </ScrollArea>

          {/* Floating jade save capsule scoped to the active content pane */}
          {dirtyCount > 0 && (
            <div
              role="region"
              aria-label={t.saveBar.regionLabel}
              className="float-bar-enter pointer-events-none absolute inset-x-0 bottom-3 z-30 flex justify-center px-3 sm:bottom-5 sm:px-6"
            >
              <div className="jade-glass-strong pointer-events-auto flex max-w-full flex-wrap items-center justify-center gap-2 rounded-2xl px-3 py-2 sm:flex-nowrap sm:gap-3 sm:rounded-full sm:py-2 sm:pr-2.5 sm:pl-4">
                <div className="flex min-w-0 items-center gap-2">
                  <StatusDot tone={hasProblems ? "error" : "warn"} size="sm" pulse={!hasProblems} />
                  <span className="min-w-0 truncate text-[13px] font-medium tabular-nums">
                    {t.saveBar.changes(dirtyCount)}
                  </span>
                </div>
                <div className="flex shrink-0 items-center gap-1.5 sm:gap-2">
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
                    className="rounded-full px-4"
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
            </div>
          )}
        </section>
      </div>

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
            <AlertDialogCancel size="sm">{t.saveBar.stay}</AlertDialogCancel>
            <AlertDialogAction variant="destructive" size="sm" onClick={() => blocker.proceed?.()}>
              {t.saveBar.leave}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}
