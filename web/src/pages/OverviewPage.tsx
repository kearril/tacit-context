import NumberFlow from "@number-flow/react";
import { AlertTriangle, ArrowRight, X } from "lucide-react";
import { AnimatePresence } from "motion/react";
import * as m from "motion/react-m";
import { useMemo, useState } from "react";
import { Link, useNavigate } from "react-router";
import { useGraph, useStatus } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ClientIcon } from "@/components/ClientIcon";
import { KnowledgeGraph, type GraphNodeData } from "@/components/KnowledgeGraph";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { formatShortDate } from "@/lib/format";
import { JELLY_SPRING, PANEL_SPRING } from "@/lib/motion";
import { pagePath, paths, workstreamPath } from "@/lib/routes";
import { cn } from "@/lib/utils";

const t = copy.overview;
const g = t.graph;

export function OverviewPage() {
  useDocumentTitle(t.title);
  const navigate = useNavigate();
  const status = useStatus();
  const graph = useGraph();

  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const [focusNonce, setFocusNonce] = useState(0);

  const nodes = useMemo(() => graph.data?.nodes ?? [], [graph.data]);
  const edges = useMemo(() => graph.data?.edges ?? [], [graph.data]);

  const nodeMap = useMemo(() => new Map(nodes.map((n) => [n.id, n])), [nodes]);

  const neighborsById = useMemo(() => {
    const map = new Map<string, GraphNodeData[]>();
    for (const n of nodes) {
      map.set(n.id, []);
    }
    const seen = new Map<string, Set<string>>();
    for (const e of edges) {
      const a = nodeMap.get(e.source);
      const b = nodeMap.get(e.target);
      if (!a || !b) continue;
      let seenA = seen.get(a.id);
      if (!seenA) {
        seenA = new Set();
        seen.set(a.id, seenA);
      }
      let seenB = seen.get(b.id);
      if (!seenB) {
        seenB = new Set();
        seen.set(b.id, seenB);
      }
      const listA = map.get(a.id);
      if (listA && !seenA.has(b.id)) {
        seenA.add(b.id);
        listA.push(b);
      }
      const listB = map.get(b.id);
      if (listB && !seenB.has(a.id)) {
        seenB.add(a.id);
        listB.push(a);
      }
    }
    return map;
  }, [nodes, edges, nodeMap]);

  const activeWorkstreams = useMemo(
    () => nodes.filter((n) => n.kind === "workstream" && n.status === "active"),
    [nodes],
  );

  const selectedNode = selectedId ? (nodeMap.get(selectedId) ?? null) : null;
  const selectedNeighbors = selectedNode ? (neighborsById.get(selectedNode.id) ?? []) : [];

  function focusNode(id: string | null) {
    setSelectedId(id);
    if (id) {
      setFocusNonce((v) => v + 1);
    }
  }

  const ctx = status.data?.context;
  const clients = status.data?.clients ?? [];
  const activeClientsCount = clients.filter((c) => c.injected || c.captured).length;
  const hasEmbedding = status.data?.embedding !== null && status.data?.embedding !== undefined;
  const vectorPct =
    ctx && hasEmbedding && ctx.totalChunks > 0 ? Math.round((ctx.embeddedChunks / ctx.totalChunks) * 100) : null;

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-y-auto px-5 pt-2 pb-4 lg:overflow-hidden">
      <div className="grid min-h-0 flex-1 grid-cols-1 gap-4 lg:grid-cols-[minmax(0,1fr)_364px]">
        {/* Left-Center ~70%: Interactive Jade Nebula Knowledge Graph */}
        <div className="flex min-h-[420px] min-w-0 flex-col">
          {graph.isPending ? (
            <Skeleton className="min-h-0 flex-1 rounded-[26px]" />
          ) : graph.isError ? (
            <div className="jade-glass-canvas flex flex-1 items-center justify-center rounded-[26px] p-8">
              <Alert variant="destructive" className="max-w-md">
                <AlertTriangle />
                <AlertTitle>{copy.common.loadFailed(graph.error.message)}</AlertTitle>
              </Alert>
            </div>
          ) : (
            <KnowledgeGraph
              nodes={nodes}
              edges={edges}
              selectedId={selectedId}
              hoveredId={hoveredId}
              focusNonce={focusNonce}
              onSelect={focusNode}
              onHover={setHoveredId}
            />
          )}
        </div>

        {/* Right ~30%: Dual-State Jade Info Side Panel */}
        <aside
          aria-label={selectedNode ? g.inspectorLabel : t.title}
          className="jade-glass relative flex min-h-0 flex-col overflow-hidden rounded-[26px]"
        >
          <AnimatePresence mode="wait" initial={false}>
            {selectedNode ? (
              <m.div
                key={`inspector-${selectedNode.id}`}
                initial={{ opacity: 0, x: 24, scale: 0.97 }}
                animate={{ opacity: 1, x: 0, scale: 1 }}
                exit={{ opacity: 0, x: 20, scale: 0.97 }}
                transition={PANEL_SPRING}
                className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto p-5"
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="inline-flex items-center gap-2 text-xs font-semibold text-muted-foreground">
                    <span
                      aria-hidden="true"
                      className="size-2.5 rounded-full"
                      style={{
                        background:
                          selectedNode.kind === "workstream"
                            ? selectedNode.status === "active"
                              ? "var(--node-ws)"
                              : "var(--node-ws-paused)"
                            : selectedNeighbors.length === 0
                              ? "var(--node-orphan)"
                              : "var(--node-page)",
                      }}
                    />
                    {selectedNode.kind === "workstream"
                      ? `${g.kindWorkstream} · ${copy.workstreams.statuses[selectedNode.status ?? "active"] ?? selectedNode.status}`
                      : selectedNeighbors.length === 0
                        ? g.kindOrphanPage
                        : g.kindPage}
                  </span>
                  <m.button
                    type="button"
                    whileHover={{ scale: 1.06 }}
                    whileTap={{ scale: 0.92 }}
                    transition={JELLY_SPRING}
                    aria-label={g.closeInspector}
                    title={g.closeInspector}
                    onClick={() => setSelectedId(null)}
                    className="inline-flex size-7 items-center justify-center rounded-full bg-muted/70 text-muted-foreground transition-colors hover:bg-muted hover:text-foreground"
                  >
                    <X className="size-3.5" aria-hidden="true" />
                  </m.button>
                </div>

                <div className="flex flex-col gap-1">
                  <h2 className="text-[19px] leading-snug font-semibold tracking-[-0.025em] text-foreground">
                    {selectedNode.title}
                  </h2>
                  <p className="font-mono text-xs text-muted-foreground">
                    {selectedNode.updated ? `${g.updatedAt(formatShortDate(selectedNode.updated))} · ` : ""}
                    {g.linkedCount(selectedNeighbors.length)}
                  </p>
                </div>

                <p className="border-t border-border/70 pt-3.5 text-[13.5px] leading-relaxed text-foreground/85">
                  {selectedNode.summary || g.noSummary}
                </p>

                <div className="flex flex-col gap-2.5">
                  <div className="flex items-center justify-between text-xs font-semibold text-muted-foreground">
                    <span>{g.linkedHeading}</span>
                    <span className="font-mono font-normal tabular-nums">{selectedNeighbors.length}</span>
                  </div>
                  {selectedNeighbors.length === 0 ? (
                    <p className="text-xs text-muted-foreground">{g.noLinks}</p>
                  ) : (
                    <div className="flex flex-wrap gap-1.5">
                      {selectedNeighbors.map((neighbor) => (
                        <m.button
                          key={neighbor.id}
                          type="button"
                          whileHover={{ y: -1, scale: 1.02 }}
                          whileTap={{ scale: 0.94 }}
                          transition={JELLY_SPRING}
                          onClick={() => focusNode(neighbor.id)}
                          className="inline-flex h-7 max-w-full items-center gap-1.5 rounded-full border border-border/80 bg-background/55 px-2.5 text-xs font-medium text-foreground transition-colors hover:border-primary/60 hover:bg-card"
                        >
                          <span
                            aria-hidden="true"
                            className="size-1.5 shrink-0 rounded-full"
                            style={{
                              background: neighbor.kind === "workstream" ? "var(--node-ws)" : "var(--node-page)",
                            }}
                          />
                          <span className="truncate">{neighbor.title}</span>
                        </m.button>
                      ))}
                    </div>
                  )}
                </div>

                <div className="mt-auto border-t border-border/70 pt-4">
                  <Button
                    render={
                      <Link
                        to={
                          selectedNode.kind === "workstream"
                            ? workstreamPath(selectedNode.slug)
                            : pagePath(selectedNode.slug)
                        }
                      />
                    }
                    nativeButton={false}
                    className="pressable h-10 w-full rounded-full no-underline"
                  >
                    <span className="truncate">
                      {selectedNode.kind === "workstream"
                        ? g.openWorkstream(selectedNode.slug)
                        : g.openPage(selectedNode.title)}
                    </span>
                    <ArrowRight data-icon="inline-end" />
                  </Button>
                </div>
              </m.div>
            ) : (
              <m.div
                key="overview-side"
                initial={{ opacity: 0, x: -20, scale: 0.97 }}
                animate={{ opacity: 1, x: 0, scale: 1 }}
                exit={{ opacity: 0, x: -16, scale: 0.97 }}
                transition={PANEL_SPRING}
                className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto p-5"
              >
                {/* Machine identity */}
                {status.isPending ? (
                  <Skeleton className="h-11 w-full rounded-xl" />
                ) : status.isError ? (
                  <Alert variant="destructive">
                    <AlertTriangle />
                    <AlertTitle>{copy.common.loadFailed(status.error.message)}</AlertTitle>
                  </Alert>
                ) : status.data ? (
                  <header className="flex flex-col gap-0.5">
                    <h1 className="text-[16px] font-semibold tracking-[-0.02em] text-foreground">
                      {status.data.machine}
                    </h1>
                    <p className="truncate font-mono text-xs text-muted-foreground">
                      {status.data.description
                        ? `${status.data.description}${status.data.listener ? ` · ${status.data.listener}` : ""}`
                        : (status.data.listener ?? t.title)}
                    </p>
                  </header>
                ) : null}

                {/* Connected clients monochrome capsule strip */}
                {status.data && (
                  <section className="flex flex-col gap-2">
                    <div className="flex items-center justify-between text-xs font-medium text-muted-foreground">
                      <span>{t.side.clients}</span>
                      {clients.length > 0 && (
                        <span className="font-mono tabular-nums">
                          {g.clientsActiveCount(activeClientsCount, clients.length)}
                        </span>
                      )}
                    </div>
                    {clients.length === 0 ? (
                      <p className="text-xs text-muted-foreground">{t.side.noClients}</p>
                    ) : (
                      <div className="flex flex-wrap gap-1.5">
                        {clients.map((client) => {
                          const state =
                            client.injected && client.captured
                              ? "full"
                              : client.injected
                                ? "injected"
                                : client.captured
                                  ? "captured"
                                  : "idle";
                          const tip =
                            state === "full"
                              ? g.clientTipFull
                              : state === "injected"
                                ? g.clientTipInjected
                                : state === "captured"
                                  ? g.clientTipCaptured
                                  : g.clientTipIdle;
                          const target = client.captured
                            ? `${paths.raw}?client=${encodeURIComponent(client.name)}`
                            : paths.settings;

                          return (
                            <Tooltip key={client.name}>
                              <TooltipTrigger
                                render={
                                  <m.button
                                    type="button"
                                    whileHover={{ y: -1, scale: 1.02 }}
                                    whileTap={{ scale: 0.94 }}
                                    transition={JELLY_SPRING}
                                    onClick={() => void navigate(target)}
                                    className={cn(
                                      "inline-flex h-7.5 items-center gap-1.5 rounded-full border border-border/80 bg-background/55 px-2.5 text-xs font-medium text-foreground transition-colors hover:border-border hover:bg-card",
                                      state === "idle" && "opacity-60",
                                    )}
                                  >
                                    <ClientIcon
                                      client={client.name}
                                      className="size-3.5 shrink-0 text-muted-foreground"
                                    />
                                    <span>{clientDisplayName(client.name)}</span>
                                    <span
                                      aria-hidden="true"
                                      className={cn(
                                        "size-1.5 rounded-full",
                                        state === "full" && "bg-status-ok",
                                        state === "injected" && "bg-primary/70",
                                        state === "captured" && "bg-status-warn",
                                        state === "idle" && "bg-muted-foreground/45",
                                      )}
                                    />
                                  </m.button>
                                }
                              />
                              <TooltipContent side="top">{tip}</TooltipContent>
                            </Tooltip>
                          );
                        })}
                      </div>
                    )}
                  </section>
                )}

                {/* Borderless 2x2 Number Flow metrics */}
                {ctx && (
                  <section aria-label={t.metricsLabel} className="grid grid-cols-2 border-y border-border/75">
                    <Link
                      to={paths.pages}
                      className="group flex flex-col gap-0.5 border-r border-b border-border/75 py-3 pr-3 pl-1 no-underline transition-colors hover:bg-muted/45"
                    >
                      <span className="text-xs text-muted-foreground">{t.metrics.pages}</span>
                      <span className="text-2xl font-semibold tracking-tight text-foreground tabular-nums transition-colors group-hover:text-primary">
                        <NumberFlow value={ctx.pages} />
                      </span>
                    </Link>

                    <Link
                      to={paths.workstreams}
                      className="group flex flex-col gap-0.5 border-b border-border/75 py-3 pr-1 pl-4 no-underline transition-colors hover:bg-muted/45"
                    >
                      <span className="text-xs text-muted-foreground">{t.metrics.workstreams}</span>
                      <div className="flex items-baseline gap-1.5">
                        <span className="text-2xl font-semibold tracking-tight text-foreground tabular-nums transition-colors group-hover:text-primary">
                          <NumberFlow value={ctx.activeWorkstreams} />
                        </span>
                        <span className="text-xs text-muted-foreground tabular-nums">
                          {t.metrics.workstreamsTotal(ctx.totalWorkstreams)}
                        </span>
                      </div>
                    </Link>

                    <Link
                      to={paths.raw}
                      className="group flex flex-col gap-0.5 border-r border-border/75 py-3 pr-3 pl-1 no-underline transition-colors hover:bg-muted/45"
                    >
                      <span className="text-xs text-muted-foreground">{t.metrics.transcripts}</span>
                      <span className="text-2xl font-semibold tracking-tight text-foreground tabular-nums transition-colors group-hover:text-primary">
                        <NumberFlow value={ctx.totalTranscripts} />
                      </span>
                    </Link>

                    <div className="flex flex-col gap-0.5 py-3 pr-1 pl-4">
                      <span className="text-xs text-muted-foreground">{t.metrics.vectors}</span>
                      {hasEmbedding ? (
                        <div className="flex items-baseline gap-1.5">
                          <span className="text-2xl font-semibold tracking-tight text-foreground tabular-nums">
                            <NumberFlow value={vectorPct ?? 0} suffix="%" />
                          </span>
                          <span className="font-mono text-[11px] text-muted-foreground tabular-nums">
                            {ctx.embeddedChunks}/{ctx.totalChunks}
                          </span>
                        </div>
                      ) : (
                        <span className="pt-1 text-xs text-muted-foreground">{t.metrics.vectorsUnconfigured}</span>
                      )}
                    </div>
                  </section>
                )}

                {/* Active workstreams quick focus list */}
                <section className="flex min-h-0 flex-1 flex-col gap-2">
                  <div className="flex items-center justify-between text-xs font-medium text-muted-foreground">
                    <span>{t.side.activeWorkstreams}</span>
                    <Link
                      to={paths.workstreams}
                      className="inline-flex items-center gap-0.5 text-primary no-underline hover:underline"
                    >
                      <span>{g.allWorkstreams}</span>
                      <ArrowRight className="size-3" aria-hidden="true" />
                    </Link>
                  </div>

                  {graph.isPending ? (
                    <div className="flex flex-col gap-2">
                      <Skeleton className="h-12 w-full rounded-xl" />
                      <Skeleton className="h-12 w-full rounded-xl" />
                    </div>
                  ) : activeWorkstreams.length === 0 ? (
                    <p className="text-xs text-muted-foreground">{t.side.noActiveWorkstreams}</p>
                  ) : (
                    <div className="flex flex-col gap-1">
                      {activeWorkstreams.map((ws) => (
                        <m.button
                          key={ws.id}
                          type="button"
                          whileHover={{ x: 3 }}
                          whileTap={{ scale: 0.97 }}
                          transition={JELLY_SPRING}
                          onMouseEnter={() => setHoveredId(ws.id)}
                          onMouseLeave={() => setHoveredId((cur) => (cur === ws.id ? null : cur))}
                          onClick={() => focusNode(ws.id)}
                          className="flex items-start gap-2.5 rounded-2xl px-2.5 py-2 text-left transition-colors hover:bg-muted/55"
                        >
                          <span
                            aria-hidden="true"
                            className="mt-1.5 size-2 shrink-0 rounded-full"
                            style={{
                              background: "var(--node-ws)",
                              boxShadow: "0 0 0 4px var(--node-ws-ring)",
                            }}
                          />
                          <span className="min-w-0 flex-1">
                            <span className="flex items-center justify-between gap-2">
                              <span className="truncate text-[13.5px] font-semibold tracking-[-0.01em] text-foreground">
                                {ws.title}
                              </span>
                              {ws.updated && (
                                <span className="shrink-0 font-mono text-[11px] text-muted-foreground tabular-nums">
                                  {formatShortDate(ws.updated)}
                                </span>
                              )}
                            </span>
                            {ws.summary && (
                              <span className="mt-0.5 block truncate text-xs text-muted-foreground">{ws.summary}</span>
                            )}
                          </span>
                        </m.button>
                      ))}
                    </div>
                  )}
                </section>
              </m.div>
            )}
          </AnimatePresence>
        </aside>
      </div>
    </div>
  );
}
