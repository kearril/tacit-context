import NumberFlow, { continuous, NumberFlowGroup } from "@number-flow/react";
import { AlertTriangle, ArrowRight, X } from "lucide-react";
import { AnimatePresence } from "motion/react";
import * as m from "motion/react-m";
import { useEffect, useMemo, useRef, useState } from "react";
import { Link, useNavigate } from "react-router";
import { useGraph, useStatus } from "@/api/queries";
import { useDocumentTitle } from "@/app/use-document-title";
import { ClientIcon } from "@/components/ClientIcon";
import { KnowledgeGraph, type GraphNodeData } from "@/components/KnowledgeGraph";
import { StatusDot, WorkstreamStatusIcon } from "@/components/StatusIndicator";
import { Alert, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { ScrollArea } from "@/components/ui/scroll-area";
import { Skeleton } from "@/components/ui/skeleton";
import { TooltipHint } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { formatDateTime, formatShortDate } from "@/lib/format";
import { JELLY_SPRING, PANEL_EXIT, PANEL_SPRING, PANEL_SWAP } from "@/lib/motion";
import { pagePath, paths, rawSessionPath, workstreamPath } from "@/lib/routes";
import { usePrefersReducedMotion } from "@/lib/theme";
import { cn } from "@/lib/utils";

const t = copy.overview;
const g = t.graph;
const NUMBER_PLUGINS = [continuous];
const NUMBER_SPIN_TIMING: EffectTiming = { duration: 760, easing: "cubic-bezier(0.22, 1, 0.36, 1)" };
const NUMBER_TRANSFORM_TIMING: EffectTiming = { duration: 640, easing: "cubic-bezier(0.22, 1, 0.36, 1)" };

export function OverviewPage({ active = true }: { readonly active?: boolean }) {
  useDocumentTitle(t.title, active);
  const navigate = useNavigate();
  const status = useStatus();
  const graph = useGraph();

  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const [hoveredClient, setHoveredClient] = useState<string | null>(null);
  const [focusNonce, setFocusNonce] = useState(0);
  const [prevActive, setPrevActive] = useState(active);
  if (prevActive !== active) {
    setPrevActive(active);
    if (!active) {
      setHoveredId(null);
      setHoveredClient(null);
    }
  }
  const inspectorScrollRef = useRef<HTMLDivElement>(null);
  const [showOrphans, setShowOrphans] = useState(true);
  const [showPaused, setShowPaused] = useState(true);
  const [showRaw, setShowRaw] = useState(false);

  const nodes = useMemo(() => graph.data?.nodes ?? [], [graph.data]);
  const edges = useMemo(() => graph.data?.edges ?? [], [graph.data]);

  const fullAdjacency = useMemo(() => {
    const map = new Map<string, Set<string>>();
    for (const n of nodes) {
      map.set(n.id, new Set());
    }
    for (const e of edges) {
      map.get(e.source)?.add(e.target);
      map.get(e.target)?.add(e.source);
    }
    return map;
  }, [nodes, edges]);

  const visibleNodes = useMemo(
    () =>
      nodes.filter((node) => {
        if (!showRaw && node.kind === "raw") return false;
        if (!showPaused && node.kind === "workstream" && node.status !== "active") return false;
        if (!showOrphans && node.kind === "page" && (fullAdjacency.get(node.id)?.size ?? 0) === 0) return false;
        return true;
      }),
    [nodes, fullAdjacency, showOrphans, showPaused, showRaw],
  );

  const visibleNodeMap = useMemo(() => new Map(visibleNodes.map((n) => [n.id, n])), [visibleNodes]);

  const visibleEdges = useMemo(
    () => edges.filter((e) => visibleNodeMap.has(e.source) && visibleNodeMap.has(e.target)),
    [edges, visibleNodeMap],
  );

  const visibleAdjacency = useMemo(() => {
    const map = new Map<string, Set<string>>();
    for (const n of visibleNodes) {
      map.set(n.id, new Set());
    }
    for (const e of visibleEdges) {
      map.get(e.source)?.add(e.target);
      map.get(e.target)?.add(e.source);
    }
    return map;
  }, [visibleNodes, visibleEdges]);

  const neighborsById = useMemo(() => {
    const map = new Map<string, GraphNodeData[]>();
    for (const n of visibleNodes) {
      map.set(n.id, []);
    }
    const seen = new Map<string, Set<string>>();
    for (const e of visibleEdges) {
      const a = visibleNodeMap.get(e.source);
      const b = visibleNodeMap.get(e.target);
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
  }, [visibleNodes, visibleEdges, visibleNodeMap]);

  const activeWorkstreams = useMemo(
    () => nodes.filter((n) => n.kind === "workstream" && n.status === "active"),
    [nodes],
  );

  const effectiveSelectedId = selectedId && visibleNodeMap.has(selectedId) ? selectedId : null;
  const effectiveHoveredId = active && hoveredId && visibleNodeMap.has(hoveredId) ? hoveredId : null;
  const selectedNode = effectiveSelectedId ? (visibleNodeMap.get(effectiveSelectedId) ?? null) : null;

  useEffect(() => {
    if (inspectorScrollRef.current) {
      inspectorScrollRef.current.scrollTop = 0;
    }
  }, [effectiveSelectedId]);
  const selectedNeighbors = useMemo(() => {
    if (!selectedNode) return [];
    const list = neighborsById.get(selectedNode.id) ?? [];
    const order = { workstream: 0, page: 1, raw: 2 } as const;
    return [...list].sort(
      (a, b) => (order[a.kind as keyof typeof order] ?? 3) - (order[b.kind as keyof typeof order] ?? 3),
    );
  }, [selectedNode, neighborsById]);

  function focusNode(id: string | null) {
    setSelectedId(id);
    if (id) {
      setFocusNonce((v) => v + 1);
    }
  }

  const ctx = status.data?.context;
  const hasCtx = Boolean(ctx);
  const prefersReducedMotion = usePrefersReducedMotion();
  const [metricsRevealed, setMetricsRevealed] = useState(false);

  useEffect(() => {
    if (!hasCtx) return;
    let raf2 = 0;
    const raf1 = requestAnimationFrame(() => {
      raf2 = requestAnimationFrame(() => setMetricsRevealed(true));
    });
    return () => {
      cancelAnimationFrame(raf1);
      cancelAnimationFrame(raf2);
    };
  }, [hasCtx]);

  const showMetricValues = metricsRevealed || prefersReducedMotion;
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
              active={active}
              totalNodes={nodes.length}
              nodes={visibleNodes}
              edges={visibleEdges}
              adjacency={visibleAdjacency}
              showOrphans={showOrphans}
              showPaused={showPaused}
              showRaw={showRaw}
              onToggleOrphans={() => {
                if (
                  showOrphans &&
                  selectedNode?.kind === "page" &&
                  (fullAdjacency.get(selectedNode.id)?.size ?? 0) === 0
                ) {
                  setSelectedId(null);
                  setHoveredId(null);
                }
                setShowOrphans((v) => !v);
              }}
              onTogglePaused={() => {
                if (showPaused && selectedNode?.kind === "workstream" && selectedNode.status !== "active") {
                  setSelectedId(null);
                  setHoveredId(null);
                }
                setShowPaused((v) => !v);
              }}
              onToggleRaw={() => {
                if (showRaw && selectedNode?.kind === "raw") {
                  setSelectedId(null);
                  setHoveredId(null);
                }
                setShowRaw((v) => !v);
              }}
              selectedId={effectiveSelectedId}
              hoveredId={effectiveHoveredId}
              hoveredClient={hoveredClient}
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
                key="inspector-panel"
                initial={{ opacity: 0, x: 16, scale: 0.985 }}
                animate={{ opacity: 1, x: 0, scale: 1, transition: PANEL_SPRING }}
                exit={{ opacity: 0, x: 10, scale: 0.99, transition: PANEL_EXIT }}
                className="flex min-h-0 flex-1 flex-col overflow-hidden"
              >
                <ScrollArea viewportRef={inspectorScrollRef} className="min-h-0 flex-1" viewportClassName="p-5">
                  <m.div
                    key={selectedNode.id}
                    initial={{ opacity: 0, y: 7 }}
                    animate={{ opacity: 1, y: 0 }}
                    transition={PANEL_SWAP}
                    className="flex flex-1 flex-col gap-4"
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span className="inline-flex items-center gap-2 text-xs font-semibold text-muted-foreground">
                        {selectedNode.kind === "workstream" ? (
                          <WorkstreamStatusIcon status={selectedNode.status ?? "active"} className="size-3.5" />
                        ) : (
                          <span
                            aria-hidden="true"
                            className="size-2.5 rounded-full"
                            style={{
                              background:
                                selectedNode.kind === "raw"
                                  ? "var(--node-raw)"
                                  : selectedNeighbors.length === 0
                                    ? "var(--node-orphan)"
                                    : "var(--node-page)",
                            }}
                          />
                        )}
                        {selectedNode.kind === "workstream"
                          ? `${g.kindWorkstream} · ${copy.workstreams.statuses[selectedNode.status ?? "active"] ?? selectedNode.status}`
                          : selectedNode.kind === "raw"
                            ? `${g.kindRaw}${selectedNode.client ? ` · ${clientDisplayName(selectedNode.client)}` : ""}`
                            : selectedNeighbors.length === 0
                              ? g.kindOrphanPage
                              : g.kindPage}
                      </span>
                      <TooltipHint content={g.closeInspector} side="left">
                        <m.button
                          type="button"
                          whileHover={{ scale: 1.06 }}
                          whileTap={{ scale: 0.92 }}
                          transition={JELLY_SPRING}
                          aria-label={g.closeInspector}
                          onClick={() => setSelectedId(null)}
                          className="inline-flex size-7 items-center justify-center rounded-full bg-muted/70 text-muted-foreground transition-colors hover:bg-muted hover:text-foreground"
                        >
                          <X className="size-3.5" aria-hidden="true" />
                        </m.button>
                      </TooltipHint>
                    </div>

                    <div className="flex flex-col gap-1">
                      <h2 className="text-[19px] leading-snug font-semibold tracking-[-0.025em] text-foreground">
                        {selectedNode.title}
                      </h2>
                      <p className="font-mono text-xs text-muted-foreground">
                        {selectedNode.kind === "raw" ? (
                          <>
                            {selectedNode.updated ? `${g.capturedAt(formatShortDate(selectedNode.updated))} · ` : ""}
                            {g.rawEntries(selectedNode.entries ?? 0)}
                          </>
                        ) : (
                          <>
                            {selectedNode.updated ? `${g.updatedAt(formatShortDate(selectedNode.updated))} · ` : ""}
                            {g.linkedCount(selectedNeighbors.length)}
                          </>
                        )}
                      </p>
                    </div>

                    <p
                      className={cn(
                        "border-t border-border/70 pt-3.5 leading-relaxed text-foreground/85",
                        selectedNode.kind === "raw"
                          ? "font-mono text-xs break-all text-muted-foreground"
                          : "text-[13.5px]",
                      )}
                    >
                      {selectedNode.summary || (selectedNode.kind === "raw" ? g.noWorkspace : g.noSummary)}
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
                          {selectedNeighbors.slice(0, 18).map((neighbor) => (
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
                                  background:
                                    neighbor.kind === "workstream"
                                      ? "var(--node-ws)"
                                      : neighbor.kind === "raw"
                                        ? "var(--node-raw)"
                                        : "var(--node-page)",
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
                                : selectedNode.kind === "raw"
                                  ? rawSessionPath(selectedNode.slug)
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
                            : selectedNode.kind === "raw"
                              ? g.openRaw
                              : g.openPage(selectedNode.title)}
                        </span>
                        <ArrowRight data-icon="inline-end" />
                      </Button>
                    </div>
                  </m.div>
                </ScrollArea>
              </m.div>
            ) : (
              <m.div
                key="overview-side"
                initial={{ opacity: 0, x: -14, scale: 0.985 }}
                animate={{ opacity: 1, x: 0, scale: 1, transition: PANEL_SPRING }}
                exit={{ opacity: 0, x: -10, scale: 0.99, transition: PANEL_EXIT }}
                className="flex min-h-0 flex-1 flex-col overflow-hidden"
              >
                <ScrollArea className="min-h-0 flex-1" viewportClassName="p-5">
                  <div className="flex flex-col gap-4">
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
                              const capture = client.capture ?? null;
                              const captureError = capture?.lastError ?? null;
                              const hasCaptureError = Boolean(captureError);
                              const scanMinutes = status.data.scanMinutes;
                              const state =
                                client.injected && client.captured
                                  ? "full"
                                  : client.injected
                                    ? "injected"
                                    : client.captured
                                      ? "captured"
                                      : "idle";
                              const dotTone = hasCaptureError
                                ? "error"
                                : state === "full"
                                  ? "ok"
                                  : state === "injected"
                                    ? "info"
                                    : state === "captured"
                                      ? "warn"
                                      : "muted";
                              const target = hasCaptureError
                                ? `${paths.settings}#logs`
                                : client.captured
                                  ? `${paths.raw}?client=${encodeURIComponent(client.name)}`
                                  : paths.settings;

                              const tip =
                                !client.captured && !client.injected ? (
                                  <span>{g.clientTipIdle}</span>
                                ) : (
                                  <>
                                    <span className="font-medium text-foreground">
                                      {client.injected ? g.clientInjected : g.clientNotInjected}
                                      {!client.captured ? ` · ${g.clientCaptureOff}` : ""}
                                    </span>
                                    {client.captured && (
                                      <div className="flex flex-col gap-0.5 text-[11.5px] text-muted-foreground">
                                        {hasCaptureError ? (
                                          <>
                                            {capture?.lastRunAt && (
                                              <span>{g.clientCaptureFailedAt(formatDateTime(capture.lastRunAt))}</span>
                                            )}
                                            {capture?.lastOkAt && (
                                              <span>{g.clientCaptureLastOk(formatDateTime(capture.lastOkAt))}</span>
                                            )}
                                            {capture?.lastCapturedAt && (
                                              <span>
                                                {g.clientCaptureLastNew(formatDateTime(capture.lastCapturedAt))}
                                              </span>
                                            )}
                                            <span className="mt-0.5 font-mono text-[11px] break-all text-status-error">
                                              {g.clientCaptureError(captureError ?? "")}
                                            </span>
                                            <span className="mt-0.5 font-medium text-primary">
                                              {g.clientCaptureClickLogs}
                                            </span>
                                          </>
                                        ) : capture?.lastOkAt ? (
                                          <>
                                            <span>{g.clientCaptureLastOk(formatDateTime(capture.lastOkAt))}</span>
                                            <span>
                                              {capture.lastCapturedAt
                                                ? g.clientCaptureLastNew(formatDateTime(capture.lastCapturedAt))
                                                : g.clientCaptureNoNew}
                                            </span>
                                            {scanMinutes === 0 && <span>{g.clientCaptureAutoOff}</span>}
                                          </>
                                        ) : (
                                          <span>
                                            {scanMinutes === 0 ? g.clientCaptureAutoOff : g.clientCapturePending}
                                          </span>
                                        )}
                                      </div>
                                    )}
                                  </>
                                );

                              return (
                                <TooltipHint key={client.name} content={tip} variant="card" side="top">
                                  <m.button
                                    type="button"
                                    whileHover={{ y: -1, scale: 1.02 }}
                                    whileTap={{ scale: 0.94 }}
                                    transition={JELLY_SPRING}
                                    onMouseEnter={() => setHoveredClient(client.name)}
                                    onMouseLeave={() => setHoveredClient((cur) => (cur === client.name ? null : cur))}
                                    onFocus={() => setHoveredClient(client.name)}
                                    onBlur={() => setHoveredClient((cur) => (cur === client.name ? null : cur))}
                                    onClick={() => void navigate(target)}
                                    className={cn(
                                      "inline-flex h-7.5 items-center gap-1.5 rounded-full border border-border/80 bg-background/55 px-2.5 text-xs font-medium text-foreground transition-colors hover:border-primary/50 hover:bg-card",
                                      hasCaptureError &&
                                        "border-status-error/50 bg-status-error/6 hover:border-status-error/70",
                                      hoveredClient === client.name &&
                                        (hasCaptureError
                                          ? "border-status-error/70 bg-card"
                                          : "border-primary/60 bg-card"),
                                      state === "idle" && "opacity-60",
                                    )}
                                  >
                                    <ClientIcon
                                      client={client.name}
                                      className="size-3.5 shrink-0 text-muted-foreground"
                                    />
                                    <span>{clientDisplayName(client.name)}</span>
                                    <StatusDot tone={dotTone} size="sm" />
                                  </m.button>
                                </TooltipHint>
                              );
                            })}
                          </div>
                        )}
                      </section>
                    )}

                    {/* Borderless 2x2 Number Flow metrics */}
                    {ctx && (
                      <NumberFlowGroup>
                        <section aria-label={t.metricsLabel} className="grid grid-cols-2 border-y border-border/75">
                          <Link
                            to={paths.pages}
                            className="group flex flex-col gap-0.5 border-r border-b border-border/75 py-3 pr-3 pl-1 no-underline transition-colors hover:bg-muted/45"
                          >
                            <span className="text-xs text-muted-foreground">{t.metrics.pages}</span>
                            <span className="text-2xl font-semibold tracking-tight text-foreground tabular-nums transition-colors group-hover:text-primary">
                              <NumberFlow
                                value={showMetricValues ? ctx.pages : 0}
                                plugins={NUMBER_PLUGINS}
                                spinTiming={NUMBER_SPIN_TIMING}
                                transformTiming={NUMBER_TRANSFORM_TIMING}
                              />
                            </span>
                          </Link>

                          <Link
                            to={paths.workstreams}
                            className="group flex flex-col gap-0.5 border-b border-border/75 py-3 pr-1 pl-4 no-underline transition-colors hover:bg-muted/45"
                          >
                            <span className="text-xs text-muted-foreground">{t.metrics.workstreams}</span>
                            <div className="flex items-baseline gap-1.5">
                              <span className="text-2xl font-semibold tracking-tight text-foreground tabular-nums transition-colors group-hover:text-primary">
                                <NumberFlow
                                  value={showMetricValues ? ctx.activeWorkstreams : 0}
                                  plugins={NUMBER_PLUGINS}
                                  spinTiming={NUMBER_SPIN_TIMING}
                                  transformTiming={NUMBER_TRANSFORM_TIMING}
                                />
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
                              <NumberFlow
                                value={showMetricValues ? ctx.totalTranscripts : 0}
                                plugins={NUMBER_PLUGINS}
                                spinTiming={NUMBER_SPIN_TIMING}
                                transformTiming={NUMBER_TRANSFORM_TIMING}
                              />
                            </span>
                          </Link>

                          <div className="flex flex-col gap-0.5 py-3 pr-1 pl-4">
                            <span className="text-xs text-muted-foreground">{t.metrics.vectors}</span>
                            {hasEmbedding ? (
                              <div className="flex items-baseline gap-1.5">
                                <span className="text-2xl font-semibold tracking-tight text-foreground tabular-nums">
                                  <NumberFlow
                                    value={showMetricValues ? (vectorPct ?? 0) : 0}
                                    suffix="%"
                                    plugins={NUMBER_PLUGINS}
                                    spinTiming={NUMBER_SPIN_TIMING}
                                    transformTiming={NUMBER_TRANSFORM_TIMING}
                                  />
                                </span>
                                <span className="font-mono text-[11px] text-muted-foreground tabular-nums">
                                  {ctx.embeddedChunks}/{ctx.totalChunks}
                                </span>
                              </div>
                            ) : (
                              <span className="pt-1 text-xs text-muted-foreground">
                                {t.metrics.vectorsUnconfigured}
                              </span>
                            )}
                          </div>
                        </section>
                      </NumberFlowGroup>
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
                              <WorkstreamStatusIcon status={ws.status ?? "active"} className="mt-1 size-3.5" />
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
                                  <span className="mt-0.5 block truncate text-xs text-muted-foreground">
                                    {ws.summary}
                                  </span>
                                )}
                              </span>
                            </m.button>
                          ))}
                        </div>
                      )}
                    </section>
                  </div>
                </ScrollArea>
              </m.div>
            )}
          </AnimatePresence>
        </aside>
      </div>
    </div>
  );
}
