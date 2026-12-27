import { useQuery } from "@tanstack/react-query";
import { AlertTriangle, Globe, Monitor, RotateCcw, Tag } from "lucide-react";
import * as m from "motion/react-m";
import { Fragment, useMemo, useState } from "react";
import { api, call } from "@/api/client";
import { queryKeys, useStatus } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ClientIcon } from "@/components/ClientIcon";
import { CopyButton } from "@/components/CopyButton";
import { DetailSwap } from "@/components/DetailSwap";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { clientDisplayName, copy } from "@/copy";
import {
  filterPersonaSections,
  type PersonaApplyTag,
  type PersonaApplyTags,
  type PersonaSectionBlock,
  serializePersonaSections,
  splitPersona,
} from "@/lib/persona";
import { NAV_PILL_SPRING } from "@/lib/motion";
import { cn } from "@/lib/utils";

const t = copy.persona;

type Selection = { readonly kind: "global" } | { readonly kind: "domain"; readonly index: number };

const BLOCK_START_RE = /^(```|~~~|\| |> |#{1,6} |[-*+] |\d+[.)] |(?:---|___|\*\*\*)\s*$)/;
const INLINE_DISALLOWED_RE = /\n\n|\n(?:```|~~~|\| |> |#{1,6} |[-*+] |\d+[.)] )/;

function canFloatInlinePill(text: string, tags: PersonaApplyTags): boolean {
  if (tags.length > 1 || (tags[0]?.length ?? 0) > 2) {
    return false;
  }
  const trimmed = text.trimStart();
  return !BLOCK_START_RE.test(trimmed) && !INLINE_DISALLOWED_RE.test(trimmed);
}

function toggleSetValue(prev: ReadonlySet<string>, value: string): ReadonlySet<string> {
  const next = new Set(prev);
  if (next.has(value)) {
    next.delete(value);
  } else {
    next.add(value);
  }
  return next;
}

function ApplyTagPills({
  tags,
  knownClients,
  className,
}: {
  readonly tags: PersonaApplyTags;
  readonly knownClients: ReadonlySet<string>;
  readonly className?: string;
}) {
  return (
    <span className={cn("inline-flex flex-wrap items-center gap-1.5", className)}>
      {tags.map((clause, clauseIdx) => (
        <span
          key={clauseIdx}
          className="inline-flex items-center gap-1 rounded-full border border-border/65 bg-surface/75 px-2 py-0.5 text-[11.5px] leading-tight font-medium text-foreground/85 select-none"
        >
          {clause.map((tag, tagIdx) => {
            const isClient = knownClients.has(tag.key);
            return (
              <Fragment key={`${tag.key}-${tagIdx}`}>
                {tagIdx > 0 && <span className="text-muted-foreground/60">/</span>}
                {isClient ? (
                  <ClientIcon client={tag.key} className="size-3.5" />
                ) : (
                  <Monitor className="size-3 shrink-0 text-muted-foreground" aria-hidden="true" />
                )}
                <span className={cn(!isClient && "font-mono text-[11px]")}>
                  {isClient ? clientDisplayName(tag.key) : tag.label}
                </span>
              </Fragment>
            );
          })}
        </span>
      ))}
    </span>
  );
}

function PersonaSectionsView({
  sections,
  knownClients,
  topRightAction,
}: {
  readonly sections: readonly PersonaSectionBlock[];
  readonly knownClients: ReadonlySet<string>;
  readonly topRightAction?: React.ReactNode;
}) {
  return (
    <div className="flex flex-col gap-7">
      {sections.map((section, idx) => {
        const showActionInline = idx === 0 && Boolean(topRightAction);
        return (
          <section key={`${section.heading}-${idx}`} className="flex flex-col gap-3">
            {section.heading ? (
              <div
                className={cn(
                  "flex flex-wrap items-center justify-between gap-x-4 gap-y-2",
                  section.level === 2 && "border-b border-border/55 pb-2",
                )}
              >
                {section.level === 2 ? (
                  <h2 className="min-w-0 text-[17px] font-semibold tracking-[-0.018em] break-words text-foreground">
                    {section.heading}
                  </h2>
                ) : (
                  <h3 className="min-w-0 text-[15px] font-semibold tracking-[-0.012em] break-words text-foreground">
                    {section.heading}
                  </h3>
                )}
                {showActionInline && <div className="shrink-0">{topRightAction}</div>}
              </div>
            ) : (
              showActionInline && <div className="flex justify-end">{topRightAction}</div>
            )}

            {section.items.map((item, itemIdx) =>
              item.kind === "markdown" ? (
                <MarkdownView key={`md-${itemIdx}`} markdown={item.markdown} />
              ) : (
                <ul key={`rules-${itemIdx}`} className="flex flex-col gap-3 pl-1">
                  {item.rules.map((rule, ruleIdx) => {
                    const floatInline = rule.tags !== null && canFloatInlinePill(rule.text, rule.tags);
                    return (
                      <li
                        key={ruleIdx}
                        className="-mx-2 flex items-start gap-2.5 rounded-lg px-2 py-1 transition-colors hover:bg-muted/35"
                      >
                        <span
                          aria-hidden="true"
                          className="mt-[10px] size-1.5 shrink-0 rounded-full bg-muted-foreground/45"
                        />
                        <div className="flow-root min-w-0 flex-1">
                          {rule.tags && (
                            <ApplyTagPills
                              tags={rule.tags}
                              knownClients={knownClients}
                              className={floatInline ? "float-left mt-[3px] mr-2" : "mb-1.5 flex"}
                            />
                          )}
                          <MarkdownView markdown={rule.text} className="[&>p:first-child]:mt-0 [&>p:last-child]:mb-0" />
                        </div>
                      </li>
                    );
                  })}
                </ul>
              ),
            )}
          </section>
        );
      })}
    </div>
  );
}

export function PersonaPage() {
  useDocumentTitle(t.title);
  const [selection, setSelection] = useState<Selection>({ kind: "global" });
  const [mobileView, setMobileView] = useState<"list" | "detail">("list");
  const [selectedClients, setSelectedClients] = useState<ReadonlySet<string>>(() => new Set());
  const [selectedMachines, setSelectedMachines] = useState<ReadonlySet<string>>(() => new Set());

  const status = useStatus();
  const persona = useQuery({
    queryKey: queryKeys.persona,
    queryFn: () => call(api.GET("/api/persona")),
    staleTime: 30_000,
  });

  const personaText = persona.data?.text ?? "";
  const parsed = useMemo(() => splitPersona(personaText), [personaText]);

  const knownClients = useMemo(() => {
    const set = new Set<string>(Object.keys(copy.clients.names).map((k) => k.toLowerCase()));
    for (const c of status.data?.clients ?? []) {
      set.add(c.name.toLowerCase());
    }
    return set;
  }, [status.data]);

  const { clientOptions, machineOptions } = useMemo(() => {
    const clients: PersonaApplyTag[] = [];
    const machines: PersonaApplyTag[] = [];
    for (const tag of parsed.allTags) {
      if (knownClients.has(tag.key)) {
        clients.push(tag);
      } else {
        machines.push(tag);
      }
    }
    return { clientOptions: clients, machineOptions: machines };
  }, [parsed.allTags, knownClients]);

  // Prune stale selections when persona tags or knownClients change asynchronously.
  const effectiveClients = useMemo(() => {
    if (selectedClients.size === 0) return selectedClients;
    const validKeys = new Set(clientOptions.map((c) => c.key));
    const pruned = new Set<string>();
    for (const key of selectedClients) {
      if (validKeys.has(key)) pruned.add(key);
    }
    return pruned;
  }, [selectedClients, clientOptions]);

  const effectiveMachines = useMemo(() => {
    if (selectedMachines.size === 0) return selectedMachines;
    const validKeys = new Set(machineOptions.map((mItem) => mItem.key));
    const pruned = new Set<string>();
    for (const key of selectedMachines) {
      if (validKeys.has(key)) pruned.add(key);
    }
    return pruned;
  }, [selectedMachines, machineOptions]);

  const activeDomain = useMemo(
    () => (selection.kind === "domain" ? (parsed.domains[selection.index] ?? null) : null),
    [parsed.domains, selection],
  );
  const isGlobalActive = activeDomain === null;

  const rawSections = activeDomain ? activeDomain.sections : parsed.globalSections;
  const hasFilters = effectiveClients.size > 0 || effectiveMachines.size > 0;

  const filteredSections = useMemo(
    () => filterPersonaSections(rawSections, effectiveClients, effectiveMachines, knownClients),
    [rawSections, effectiveClients, effectiveMachines, knownClients],
  );

  const copyPayload = useMemo(
    () =>
      serializePersonaSections(
        filteredSections,
        activeDomain ? { name: activeDomain.name, trigger: activeDomain.trigger } : undefined,
      ),
    [filteredSections, activeDomain],
  );

  const selectionKey =
    activeDomain && selection.kind === "domain" ? `domain:${selection.index}:${activeDomain.name}` : "global";

  function clearFilters() {
    setSelectedClients(new Set());
    setSelectedMachines(new Set());
  }

  const list = persona.isPending ? (
    <div className="flex flex-col gap-2 p-3.5">
      <Skeleton className="h-10 w-full rounded-xl" />
      <Skeleton className="h-10 w-full rounded-xl" />
      <Skeleton className="h-10 w-full rounded-xl" />
    </div>
  ) : persona.isError ? (
    <div className="p-3.5">
      <Alert variant="destructive">
        <AlertTriangle />
        <AlertTitle className="flex items-center justify-between gap-2">
          <span>{copy.common.loadFailed(persona.error.message)}</span>
          <Button type="button" variant="outline" size="xs" onClick={() => void persona.refetch()}>
            {copy.common.retry}
          </Button>
        </AlertTitle>
      </Alert>
    </div>
  ) : !personaText.trim() ? (
    <div className="px-4 py-10 text-center">
      <p className="text-sm font-medium text-foreground">{t.empty}</p>
      <p className="mt-1 text-xs text-muted-foreground">{t.subtitle}</p>
    </div>
  ) : (
    <div className="flex flex-col gap-4 p-3.5">
      {/* Multi-select filter toggles at top (applies to both Global and Domains) */}
      {(clientOptions.length > 0 || machineOptions.length > 0) && (
        <div className="flex flex-col gap-3 border-b border-border/50 pb-3.5">
          {clientOptions.length > 0 && (
            <div className="flex flex-col gap-2">
              <div className="flex items-center justify-between px-1">
                <span className="text-[11px] font-medium tracking-wide text-muted-foreground">{t.filterClients}</span>
                {hasFilters && (
                  <button
                    type="button"
                    onClick={clearFilters}
                    className="pressable inline-flex items-center gap-1 rounded-full px-1.5 py-0.5 text-[11px] font-medium text-muted-foreground transition-colors hover:bg-muted/65 hover:text-foreground"
                  >
                    <RotateCcw className="size-2.5" aria-hidden="true" />
                    <span>{t.clearFilters}</span>
                  </button>
                )}
              </div>
              <div role="group" aria-label={t.filterClients} className="flex flex-wrap gap-1.5">
                {clientOptions.map((client) => {
                  const active = effectiveClients.has(client.key);
                  return (
                    <button
                      key={client.key}
                      type="button"
                      aria-pressed={active}
                      onClick={() => setSelectedClients((prev) => toggleSetValue(prev, client.key))}
                      className={cn(
                        "pressable inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-[12px] font-medium transition-colors",
                        active
                          ? "jade-pill-active text-foreground ring-1 ring-primary/35"
                          : "bg-muted/50 text-muted-foreground hover:bg-muted/85 hover:text-foreground",
                      )}
                    >
                      <ClientIcon client={client.key} className="size-3.5" />
                      <span>{clientDisplayName(client.key)}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          )}

          {machineOptions.length > 0 && (
            <div className="flex flex-col gap-2">
              <div className="flex items-center justify-between px-1">
                <span className="text-[11px] font-medium tracking-wide text-muted-foreground">{t.filterMachines}</span>
                {clientOptions.length === 0 && hasFilters && (
                  <button
                    type="button"
                    onClick={clearFilters}
                    className="pressable inline-flex items-center gap-1 rounded-full px-1.5 py-0.5 text-[11px] font-medium text-muted-foreground transition-colors hover:bg-muted/65 hover:text-foreground"
                  >
                    <RotateCcw className="size-2.5" aria-hidden="true" />
                    <span>{t.clearFilters}</span>
                  </button>
                )}
              </div>
              <div role="group" aria-label={t.filterMachines} className="flex flex-wrap gap-1.5">
                {machineOptions.map((machine) => {
                  const active = effectiveMachines.has(machine.key);
                  return (
                    <button
                      key={machine.key}
                      type="button"
                      aria-pressed={active}
                      onClick={() => setSelectedMachines((prev) => toggleSetValue(prev, machine.key))}
                      className={cn(
                        "pressable inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 font-mono text-[11.5px] font-medium transition-colors",
                        active
                          ? "jade-pill-active text-foreground ring-1 ring-primary/35"
                          : "bg-muted/50 text-muted-foreground hover:bg-muted/85 hover:text-foreground",
                      )}
                    >
                      <Monitor className="size-3 shrink-0 opacity-75" aria-hidden="true" />
                      <span>{machine.label}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          )}
        </div>
      )}

      {/* Navigation: Global persona */}
      <div className="flex flex-col gap-1">
        <button
          type="button"
          aria-current={isGlobalActive ? "page" : undefined}
          onClick={() => {
            setSelection({ kind: "global" });
            setMobileView("detail");
          }}
          className={cn(
            "pressable relative flex w-full items-center gap-2.5 rounded-xl px-3 py-2.5 text-left text-[13.5px] transition-colors",
            isGlobalActive
              ? "font-medium text-foreground"
              : "text-muted-foreground hover:bg-muted/50 hover:text-foreground",
          )}
        >
          {isGlobalActive && (
            <m.span
              layoutId="persona-nav-pill"
              transition={NAV_PILL_SPRING}
              className="jade-pill-active absolute inset-0 rounded-xl"
            />
          )}
          <Globe className="relative z-10 size-4 shrink-0 opacity-80" aria-hidden="true" />
          <span className="relative z-10 truncate">{t.global}</span>
        </button>
      </div>

      {/* Domain list: icon + title only */}
      {parsed.domains.length > 0 && (
        <div className="flex flex-col gap-1.5">
          <div className="flex items-center justify-between px-2">
            <span className="text-[11px] font-medium tracking-wide text-muted-foreground">{t.domainsHeading}</span>
            <span className="font-mono text-[11px] text-muted-foreground/75 tabular-nums">{parsed.domains.length}</span>
          </div>
          <ul className="flex flex-col gap-1">
            {parsed.domains.map((domain, index) => {
              const active = selection.kind === "domain" && selection.index === index;
              return (
                <li key={`${domain.name}-${index}`}>
                  <button
                    type="button"
                    aria-current={active ? "page" : undefined}
                    onClick={() => {
                      setSelection({ kind: "domain", index });
                      setMobileView("detail");
                    }}
                    className={cn(
                      "pressable relative flex w-full items-center gap-2 rounded-xl px-3 py-2 text-left transition-colors",
                      active
                        ? "font-medium text-foreground"
                        : "text-muted-foreground hover:bg-muted/50 hover:text-foreground",
                    )}
                  >
                    {active && (
                      <m.span
                        layoutId="persona-nav-pill"
                        transition={NAV_PILL_SPRING}
                        className="jade-pill-active absolute inset-0 rounded-xl"
                      />
                    )}
                    <Tag className="relative z-10 size-3.5 shrink-0 opacity-75" aria-hidden="true" />
                    <span className="relative z-10 truncate font-mono text-[12.5px]">{domain.name}</span>
                  </button>
                </li>
              );
            })}
          </ul>
        </div>
      )}
    </div>
  );

  const copyButton = (
    <CopyButton
      value={copyPayload}
      label={hasFilters ? t.copyFiltered : t.copyMarkdown}
      variant="outline"
      size="sm"
      showText
      className="rounded-full"
    />
  );

  const detail = (
    <div className="mx-auto flex w-full max-w-3xl flex-col gap-5 px-5 py-5 sm:px-8 sm:py-7">
      {persona.isPending ? (
        <div className="flex flex-col gap-3">
          <Skeleton className="h-7 w-40" />
          <Skeleton className="h-4 w-full" />
          <Skeleton className="h-4 w-5/6" />
          <Skeleton className="h-4 w-3/4" />
        </div>
      ) : persona.isError ? (
        <Alert variant="destructive">
          <AlertTriangle />
          <AlertTitle className="flex items-center justify-between gap-2">
            <span>{copy.common.loadFailed(persona.error.message)}</span>
            <Button type="button" variant="outline" size="xs" onClick={() => void persona.refetch()}>
              {copy.common.retry}
            </Button>
          </AlertTitle>
        </Alert>
      ) : !personaText.trim() ? (
        <Empty className="py-16">
          <EmptyHeader>
            <EmptyTitle>{t.empty}</EmptyTitle>
            <EmptyDescription>{t.subtitle}</EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : (
        <DetailSwap swapKey={selectionKey}>
          {activeDomain && (
            <header className="flex flex-wrap items-start justify-between gap-3 border-b border-border/55 pb-4">
              <div className="min-w-[min(100%,12rem)] flex-1">
                <h1 className="font-mono text-lg font-semibold tracking-[-0.02em] break-words text-foreground">
                  {activeDomain.name}
                </h1>
                {activeDomain.trigger && (
                  <p className="mt-1 text-xs text-muted-foreground">{t.triggerLine(activeDomain.trigger)}</p>
                )}
              </div>
              {filteredSections.length > 0 && copyButton}
            </header>
          )}

          {filteredSections.length === 0 ? (
            <Empty className="py-16">
              <EmptyHeader>
                <EmptyTitle>{hasFilters ? t.emptyFiltered : t.emptyRules}</EmptyTitle>
                {hasFilters ? (
                  <Button type="button" variant="outline" size="sm" onClick={clearFilters} className="mt-2">
                    <RotateCcw data-icon="inline-start" />
                    {t.clearFilters}
                  </Button>
                ) : (
                  <EmptyDescription>{t.subtitle}</EmptyDescription>
                )}
              </EmptyHeader>
            </Empty>
          ) : (
            <PersonaSectionsView
              sections={filteredSections}
              knownClients={knownClients}
              topRightAction={activeDomain ? undefined : copyButton}
            />
          )}
        </DetailSwap>
      )}
    </div>
  );

  return (
    <SplitPane
      listClassName="md:w-64 xl:w-72"
      list={list}
      detail={detail}
      detailScrollKey={selectionKey}
      mobileView={mobileView}
      onMobileBack={() => setMobileView("list")}
    />
  );
}
