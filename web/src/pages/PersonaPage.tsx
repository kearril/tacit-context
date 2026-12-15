import { useQuery } from "@tanstack/react-query";
import { AlertTriangle, Globe, Monitor, RotateCcw, Tag } from "lucide-react";
import * as m from "motion/react-m";
import { Fragment, useMemo, useState } from "react";
import { api, call } from "@/api/client";
import { queryKeys, useStatus } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ClientIcon } from "@/components/ClientIcon";
import { CopyButton } from "@/components/CopyButton";
import { MarkdownView } from "@/components/MarkdownView";
import { SplitPane } from "@/components/SplitPane";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Empty, EmptyDescription, EmptyHeader, EmptyTitle } from "@/components/ui/empty";
import { Skeleton } from "@/components/ui/skeleton";
import { clientDisplayName, copy } from "@/copy";
import {
  filterPersonaSections,
  serializePersonaSections,
  splitPersona,
  type PersonaApplyTags,
  type PersonaSectionBlock,
} from "@/lib/format";
import { NAV_PILL_SPRING, PANEL_SWAP } from "@/lib/motion";
import { cn } from "@/lib/utils";

const t = copy.persona;

type Selection = { readonly kind: "global" } | { readonly kind: "domain"; readonly name: string };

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
          {clause.map((rawTag, tagIdx) => {
            const tag = rawTag.toLowerCase();
            const isClient = knownClients.has(tag);
            return (
              <Fragment key={tag}>
                {tagIdx > 0 && <span className="text-muted-foreground/60">/</span>}
                {isClient ? (
                  <ClientIcon client={tag} colored className="size-3.5" />
                ) : (
                  <Monitor className="size-3 shrink-0 text-muted-foreground" aria-hidden="true" />
                )}
                <span className={cn(!isClient && "font-mono text-[11px]")}>
                  {isClient ? clientDisplayName(tag) : rawTag}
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
                  "flex items-center justify-between gap-4",
                  section.level === 2 && "border-b border-border/55 pb-2",
                )}
              >
                {section.level === 2 ? (
                  <h2 className="text-[17px] font-semibold tracking-[-0.018em] text-foreground">{section.heading}</h2>
                ) : (
                  <h3 className="text-[15px] font-semibold tracking-[-0.012em] text-foreground">{section.heading}</h3>
                )}
                {showActionInline && <div className="shrink-0">{topRightAction}</div>}
              </div>
            ) : (
              showActionInline && <div className="flex justify-end">{topRightAction}</div>
            )}

            {section.looseMarkdown && <MarkdownView markdown={section.looseMarkdown} />}

            {section.rules.length > 0 && (
              <ul className="flex flex-col gap-2.5 pl-1">
                {section.rules.map((rule, ruleIdx) => {
                  const startsWithBlock = /^(```|~~~|\| |> |#{1,6} )/.test(rule.text.trimStart());
                  return (
                    <li key={ruleIdx} className="flex items-start gap-2.5">
                      <span
                        aria-hidden="true"
                        className="mt-[10px] size-1.5 shrink-0 rounded-full bg-muted-foreground/45"
                      />
                      <div className="flow-root min-w-0 flex-1">
                        {rule.tags && (
                          <ApplyTagPills
                            tags={rule.tags}
                            knownClients={knownClients}
                            className={startsWithBlock ? "mb-1.5 flex" : "float-left mt-[3px] mr-2"}
                          />
                        )}
                        <MarkdownView markdown={rule.text} className="[&>p:first-child]:mt-0 [&>p:last-child]:mb-0" />
                      </div>
                    </li>
                  );
                })}
              </ul>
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
    const clients: string[] = [];
    const machines: string[] = [];
    for (const tag of parsed.allTags) {
      if (knownClients.has(tag)) {
        clients.push(tag);
      } else {
        machines.push(tag);
      }
    }
    return { clientOptions: clients, machineOptions: machines };
  }, [parsed.allTags, knownClients]);

  const activeDomain = useMemo(
    () => (selection.kind === "domain" ? (parsed.domains.find((d) => d.name === selection.name) ?? null) : null),
    [parsed.domains, selection],
  );

  const rawSections = activeDomain ? activeDomain.sections : parsed.globalSections;
  const hasFilters = selectedClients.size > 0 || selectedMachines.size > 0;

  const filteredSections = useMemo(
    () => filterPersonaSections(rawSections, selectedClients, selectedMachines, knownClients),
    [rawSections, selectedClients, selectedMachines, knownClients],
  );

  const copyPayload = useMemo(
    () =>
      serializePersonaSections(
        filteredSections,
        activeDomain ? { name: activeDomain.name, trigger: activeDomain.trigger } : undefined,
      ),
    [filteredSections, activeDomain],
  );

  const selectionKey = selection.kind === "domain" ? `domain:${selection.name}` : "global";

  function clearFilters() {
    setSelectedClients(new Set());
    setSelectedMachines(new Set());
  }

  const list = (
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
                  const active = selectedClients.has(client);
                  return (
                    <button
                      key={client}
                      type="button"
                      aria-pressed={active}
                      onClick={() => setSelectedClients((prev) => toggleSetValue(prev, client))}
                      className={cn(
                        "pressable inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-[12px] font-medium transition-all",
                        active
                          ? "jade-pill-active text-foreground ring-1 ring-primary/35"
                          : "bg-muted/50 text-muted-foreground hover:bg-muted/85 hover:text-foreground",
                      )}
                    >
                      <ClientIcon client={client} colored className="size-3.5" />
                      <span>{clientDisplayName(client)}</span>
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
                  const active = selectedMachines.has(machine);
                  return (
                    <button
                      key={machine}
                      type="button"
                      aria-pressed={active}
                      onClick={() => setSelectedMachines((prev) => toggleSetValue(prev, machine))}
                      className={cn(
                        "pressable inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 font-mono text-[11.5px] font-medium transition-all",
                        active
                          ? "jade-pill-active text-foreground ring-1 ring-primary/35"
                          : "bg-muted/50 text-muted-foreground hover:bg-muted/85 hover:text-foreground",
                      )}
                    >
                      <Monitor className="size-3 shrink-0 opacity-75" aria-hidden="true" />
                      <span>{machine}</span>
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
          onClick={() => setSelection({ kind: "global" })}
          className={cn(
            "pressable relative flex w-full items-center gap-2.5 rounded-2xl px-3 py-2.5 text-left text-[13.5px] transition-colors",
            selection.kind === "global"
              ? "font-medium text-foreground"
              : "text-muted-foreground hover:bg-muted/50 hover:text-foreground",
          )}
        >
          {selection.kind === "global" && (
            <m.span
              layoutId="persona-nav-pill"
              transition={NAV_PILL_SPRING}
              className="jade-pill-active absolute inset-0 rounded-2xl"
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
            {parsed.domains.map((domain) => {
              const active = selection.kind === "domain" && selection.name === domain.name;
              return (
                <li key={domain.name}>
                  <button
                    type="button"
                    onClick={() => setSelection({ kind: "domain", name: domain.name })}
                    className={cn(
                      "pressable relative flex w-full items-center gap-2 rounded-2xl px-3 py-2 text-left transition-colors",
                      active
                        ? "font-medium text-foreground"
                        : "text-muted-foreground hover:bg-muted/50 hover:text-foreground",
                    )}
                  >
                    {active && (
                      <m.span
                        layoutId="persona-nav-pill"
                        transition={NAV_PILL_SPRING}
                        className="jade-pill-active absolute inset-0 rounded-2xl"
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
    <div className="mx-auto flex max-w-5xl flex-col gap-5 px-8 py-7">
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
          <AlertTitle>{copy.common.loadFailed(persona.error.message)}</AlertTitle>
        </Alert>
      ) : !personaText.trim() ? (
        <Empty className="py-16">
          <EmptyHeader>
            <EmptyTitle>{t.empty}</EmptyTitle>
            <EmptyDescription>{t.subtitle}</EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : (
        <m.div
          key={selectionKey}
          initial={{ opacity: 0, y: 6 }}
          animate={{ opacity: 1, y: 0 }}
          transition={PANEL_SWAP}
          className="flex flex-col gap-6"
        >
          {activeDomain && (
            <header className="flex items-start justify-between gap-4 border-b border-border/55 pb-4">
              <div className="min-w-0">
                <h1 className="font-mono text-lg font-semibold tracking-[-0.02em] text-foreground">
                  {activeDomain.name}
                </h1>
                {activeDomain.trigger && (
                  <p className="mt-1 text-xs text-muted-foreground">
                    {t.triggerPrefix}：{activeDomain.trigger}
                  </p>
                )}
              </div>
              {filteredSections.length > 0 && copyButton}
            </header>
          )}

          {filteredSections.length === 0 ? (
            <Empty className="py-16">
              <EmptyHeader>
                <EmptyTitle>{t.emptyFiltered}</EmptyTitle>
                {hasFilters && (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={clearFilters}
                    className="mt-2 rounded-full"
                  >
                    <RotateCcw data-icon="inline-start" />
                    {t.clearFilters}
                  </Button>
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
        </m.div>
      )}
    </div>
  );

  return <SplitPane listClassName="w-64 xl:w-72" list={list} detail={detail} detailScrollKey={selectionKey} />;
}
