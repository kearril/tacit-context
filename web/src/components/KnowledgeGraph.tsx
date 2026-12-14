import {
  forceCenter,
  forceCollide,
  forceLink,
  forceManyBody,
  forceSimulation,
  forceX,
  forceY,
  type Simulation,
  type SimulationLinkDatum,
  type SimulationNodeDatum,
} from "d3-force";
import { LocateFixed, Minus, Plus, Search } from "lucide-react";
import * as m from "motion/react-m";
import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router";
import type { components } from "@/api/schema";
import { Button } from "@/components/ui/button";
import { copy } from "@/copy";
import { JELLY_SPRING } from "@/lib/motion";
import { paths } from "@/lib/routes";
import { usePrefersReducedMotion, useTheme } from "@/lib/theme";
import { cn } from "@/lib/utils";

export type GraphNodeData = components["schemas"]["GraphNode"];
type GraphEdgeData = components["schemas"]["GraphEdge"];

interface SimNode extends SimulationNodeDatum {
  readonly data: GraphNodeData;
  readonly degree: number;
  readonly isOrphan: boolean;
  readonly radius: number;
  readonly pillWidth: number;
  x: number;
  y: number;
  vx: number;
  vy: number;
}

interface SimLink extends SimulationLinkDatum<SimNode> {
  readonly id: string;
  source: SimNode;
  target: SimNode;
}

interface GraphLayout {
  readonly nodes: SimNode[];
  readonly links: SimLink[];
}

interface LivePositionsState {
  readonly layout: GraphLayout | null;
  readonly positions: ReadonlyMap<string, { readonly x: number; readonly y: number }>;
}

interface DragState {
  readonly node: SimNode;
  readonly pointerId: number;
  readonly startX: number;
  readonly startY: number;
  moved: boolean;
}

interface PanState {
  readonly pointerId: number;
  readonly startX: number;
  readonly startY: number;
  readonly baseX: number;
  readonly baseY: number;
  moved: boolean;
}

interface KnowledgeGraphProps {
  readonly nodes: readonly GraphNodeData[];
  readonly edges: readonly GraphEdgeData[];
  readonly selectedId: string | null;
  readonly hoveredId: string | null;
  readonly focusNonce: number;
  readonly onSelect: (id: string | null) => void;
  readonly onHover: (id: string | null) => void;
}

const gCopy = copy.overview.graph;
const DRAG_DEADZONE_PX = 4;

const LazyMeshGradient = lazy(() =>
  import("@paper-design/shaders-react").then((mod) => ({ default: mod.MeshGradient })),
);

function supportsWebGL2(): boolean {
  if (typeof document === "undefined" || typeof WebGL2RenderingContext === "undefined") return false;
  try {
    const canvas = document.createElement("canvas");
    return Boolean(canvas.getContext("webgl2"));
  } catch {
    return false;
  }
}

function estimatePillWidth(label: string): number {
  let units = 0;
  for (const ch of label) {
    units += ch.charCodeAt(0) > 127 ? 1.7 : 1;
  }
  return Math.max(120, Math.min(216, Math.round(units * 7.6 + 68)));
}

function createSimulation(simNodes: SimNode[], simLinks: SimLink[]): Simulation<SimNode, SimLink> {
  return forceSimulation<SimNode>(simNodes)
    .force(
      "link",
      forceLink<SimNode, SimLink>(simLinks)
        .id((d) => d.data.id)
        .distance((link) =>
          link.source.data.kind === "workstream" || link.target.data.kind === "workstream" ? 152 : 118,
        )
        .strength(0.55),
    )
    .force(
      "charge",
      forceManyBody<SimNode>().strength((d) => (d.data.kind === "workstream" ? -480 : -290)),
    )
    .force(
      "collide",
      forceCollide<SimNode>()
        .radius((d) => d.radius + 20)
        .iterations(3),
    )
    .force("center", forceCenter(0, 0).strength(0.05))
    .force(
      "x",
      forceX<SimNode>(0).strength((d) => (d.isOrphan ? 0.025 : 0.055)),
    )
    .force(
      "y",
      forceY<SimNode>(0).strength((d) => (d.isOrphan ? 0.025 : 0.055)),
    )
    .alphaDecay(0.032)
    .velocityDecay(0.36);
}

function buildGraphLayout(
  nodes: readonly GraphNodeData[],
  edges: readonly GraphEdgeData[],
  adjacency: ReadonlyMap<string, ReadonlySet<string>>,
): GraphLayout {
  if (nodes.length === 0) {
    return { nodes: [], links: [] };
  }

  const simNodes: SimNode[] = nodes.map((data, index) => {
    const degree = adjacency.get(data.id)?.size ?? 0;
    const isOrphan = degree === 0;
    const isWs = data.kind === "workstream";
    const angle = (index / Math.max(1, nodes.length)) * Math.PI * 2;
    const ring = isWs ? 120 : isOrphan ? 280 : 195 + (index % 3) * 34;
    const pillWidth = isWs ? estimatePillWidth(data.title) : 0;
    return {
      data,
      degree,
      isOrphan,
      pillWidth,
      radius: isWs ? Math.max(48, pillWidth / 2 + 6) : Math.min(18, 12.5 + degree * 1.15),
      x: Math.cos(angle) * ring,
      y: Math.sin(angle) * ring,
      vx: 0,
      vy: 0,
    };
  });

  const nodeById = new Map(simNodes.map((n) => [n.data.id, n]));
  const simLinks: SimLink[] = [];
  for (const e of edges) {
    const source = nodeById.get(e.source);
    const target = nodeById.get(e.target);
    if (source && target) {
      simLinks.push({ id: `${e.source}->${e.target}`, source, target });
    }
  }

  // Warm up synchronously so first render is calm and evenly spaced without initial jitter.
  const warmup = createSimulation(simNodes, simLinks);
  warmup.stop();
  for (let i = 0; i < 110; i++) {
    warmup.tick();
  }

  return { nodes: simNodes, links: simLinks };
}

export function KnowledgeGraph({
  nodes,
  edges,
  selectedId,
  hoveredId,
  focusNonce,
  onSelect,
  onHover,
}: KnowledgeGraphProps) {
  const { resolved } = useTheme();
  const reducedMotion = usePrefersReducedMotion();
  const hasWebGL = useMemo(() => supportsWebGL2(), []);

  const [searchQuery, setSearchQuery] = useState("");
  const [showOrphans, setShowOrphans] = useState(true);
  const [showPaused, setShowPaused] = useState(true);
  const [viewportSize, setViewportSize] = useState({ width: 860, height: 620 });
  const [camera, setCamera] = useState({ x: 0, y: 0, k: 0.96 });

  const containerRef = useRef<HTMLDivElement>(null);
  const svgRef = useRef<SVGSVGElement>(null);
  const simRef = useRef<Simulation<SimNode, SimLink> | null>(null);
  const camTargetRef = useRef({ x: 0, y: 0, k: 0.96 });
  const camCurrentRef = useRef({ x: 0, y: 0, k: 0.96 });
  const camRafRef = useRef<number | null>(null);

  const dragRef = useRef<DragState | null>(null);
  const panRef = useRef<PanState | null>(null);

  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    const update = () => {
      const rect = el.getBoundingClientRect();
      if (rect.width > 0 && rect.height > 0) {
        setViewportSize({ width: rect.width, height: rect.height });
      }
    };
    update();
    if (typeof ResizeObserver === "undefined") return;
    const ro = new ResizeObserver(update);
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  const adjacency = useMemo(() => {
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

  const initialLayout = useMemo(() => buildGraphLayout(nodes, edges, adjacency), [nodes, edges, adjacency]);
  const [liveState, setLiveState] = useState<LivePositionsState>({ layout: null, positions: new Map() });
  const liveStateRef = useRef<LivePositionsState>(liveState);
  const activePositions = liveState.layout === initialLayout ? liveState.positions : null;

  const kickCamera = useCallback(() => {
    if (reducedMotion) {
      camCurrentRef.current = { ...camTargetRef.current };
      setCamera({ ...camCurrentRef.current });
      return;
    }
    if (camRafRef.current !== null) return;
    const step = () => {
      const cur = camCurrentRef.current;
      const tgt = camTargetRef.current;
      cur.x += (tgt.x - cur.x) * 0.18;
      cur.y += (tgt.y - cur.y) * 0.18;
      cur.k += (tgt.k - cur.k) * 0.18;
      setCamera({ x: cur.x, y: cur.y, k: cur.k });
      if (Math.abs(tgt.x - cur.x) < 0.35 && Math.abs(tgt.y - cur.y) < 0.35 && Math.abs(tgt.k - cur.k) < 0.002) {
        cur.x = tgt.x;
        cur.y = tgt.y;
        cur.k = tgt.k;
        setCamera({ ...cur });
        camRafRef.current = null;
      } else {
        camRafRef.current = requestAnimationFrame(step);
      }
    };
    camRafRef.current = requestAnimationFrame(step);
  }, [reducedMotion]);

  useEffect(() => {
    return () => {
      if (camRafRef.current !== null) cancelAnimationFrame(camRafRef.current);
    };
  }, []);

  useEffect(() => {
    simRef.current?.stop();
    dragRef.current = null;
    if (initialLayout.nodes.length === 0) {
      simRef.current = null;
      return;
    }

    const simulation = createSimulation(initialLayout.nodes, initialLayout.links);
    simulation.alpha(0);
    simulation.stop();

    let rafId: number | null = null;
    simulation.on("tick", () => {
      if (rafId !== null) return;
      rafId = requestAnimationFrame(() => {
        rafId = null;
        const next = new Map<string, { readonly x: number; readonly y: number }>();
        for (const n of initialLayout.nodes) {
          next.set(n.data.id, { x: n.x, y: n.y });
        }
        const nextState: LivePositionsState = { layout: initialLayout, positions: next };
        liveStateRef.current = nextState;
        setLiveState(nextState);
      });
    });

    simRef.current = simulation;
    return () => {
      simulation.stop();
      if (rafId !== null) cancelAnimationFrame(rafId);
    };
  }, [initialLayout]);

  useEffect(() => {
    if (!selectedId || focusNonce === 0) return;
    const node = initialLayout.nodes.find((n) => n.data.id === selectedId);
    if (!node) return;
    const currentLive = liveStateRef.current;
    const live = currentLive.layout === initialLayout ? currentLive.positions.get(node.data.id) : undefined;
    const x = live?.x ?? node.x;
    const y = live?.y ?? node.y;
    const nextK = Math.max(camTargetRef.current.k, 1.12);
    camTargetRef.current = { x: -x * nextK, y: -y * nextK, k: nextK };
    kickCamera();
  }, [selectedId, focusNonce, initialLayout, kickCamera]);

  const isNodeVisible = useCallback(
    (node: SimNode) => {
      if (!showOrphans && node.isOrphan) return false;
      if (!showPaused && node.data.kind === "workstream" && node.data.status !== "active") return false;
      return true;
    },
    [showOrphans, showPaused],
  );

  function screenToWorld(clientX: number, clientY: number) {
    const rect = containerRef.current?.getBoundingClientRect();
    if (!rect) return { x: 0, y: 0 };
    const sx = clientX - rect.left - rect.width / 2;
    const sy = clientY - rect.top - rect.height / 2;
    return {
      x: (sx - camCurrentRef.current.x) / camCurrentRef.current.k,
      y: (sy - camCurrentRef.current.y) / camCurrentRef.current.k,
    };
  }

  function zoomBy(factor: number) {
    camTargetRef.current.k = Math.min(2.2, Math.max(0.45, camTargetRef.current.k * factor));
    kickCamera();
  }

  function resetCamera() {
    camTargetRef.current = { x: 0, y: 0, k: 0.96 };
    kickCamera();
  }

  function releasePointerCaptureSafely(pointerId: number) {
    try {
      if (svgRef.current?.hasPointerCapture?.(pointerId)) {
        svgRef.current.releasePointerCapture(pointerId);
      }
    } catch {
      // Ignore environments without pointer capture (e.g. jsdom).
    }
  }

  function finishDrag(allowClickSelect: boolean) {
    const drag = dragRef.current;
    if (!drag) return;
    releasePointerCaptureSafely(drag.pointerId);
    drag.node.fx = null;
    drag.node.fy = null;
    if (drag.moved) {
      simRef.current?.alphaTarget(0);
    }
    dragRef.current = null;
    if (allowClickSelect && !drag.moved) {
      onSelect(drag.node.data.id);
    }
  }

  function finishPan(allowClearSelect: boolean) {
    const pan = panRef.current;
    if (!pan) return;
    releasePointerCaptureSafely(pan.pointerId);
    panRef.current = null;
    if (allowClearSelect && !pan.moved && selectedId) {
      onSelect(null);
    }
  }

  // Wheel zoom requires non-passive listener so preventDefault stops page scroll.
  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    const onWheel = (ev: WheelEvent) => {
      ev.preventDefault();
      const factor = ev.deltaY < 0 ? 1.11 : 0.9;
      camTargetRef.current.k = Math.min(2.2, Math.max(0.45, camTargetRef.current.k * factor));
      kickCamera();
    };
    el.addEventListener("wheel", onWheel, { passive: false });
    return () => el.removeEventListener("wheel", onWheel);
  }, [kickCamera]);

  const posOf = (node: SimNode) => activePositions?.get(node.data.id) ?? { x: node.x, y: node.y };

  const visibleNodes = initialLayout.nodes.filter(isNodeVisible);
  const visibleIds = new Set(visibleNodes.map((n) => n.data.id));
  const visibleLinks = initialLayout.links.filter(
    (l) => visibleIds.has(l.source.data.id) && visibleIds.has(l.target.data.id),
  );

  const clusterAuras = visibleNodes
    .filter((n) => n.data.kind === "workstream" && n.data.status === "active" && n.degree > 0)
    .map((ws) => {
      const neighbors = visibleNodes.filter((n) => adjacency.get(ws.data.id)?.has(n.data.id));
      const members = [ws, ...neighbors].map(posOf);
      const cx = members.reduce((sum, item) => sum + item.x, 0) / members.length;
      const cy = members.reduce((sum, item) => sum + item.y, 0) / members.length;
      const maxDist = members.reduce((max, item) => Math.max(max, Math.hypot(item.x - cx, item.y - cy)), 80);
      return { id: ws.data.id, cx, cy, r: maxDist + 74 };
    });

  const focusId = hoveredId ?? selectedId;
  const queryNeedle = searchQuery.trim().toLowerCase();

  if (nodes.length === 0) {
    const shaderColors =
      resolved === "dark" ? ["#0e1726", "#17314f", "#123c3b", "#20244a"] : ["#eef6fb", "#cfe6fb", "#cef0e6", "#e4e3fb"];

    return (
      <div
        ref={containerRef}
        className="jade-glass-canvas relative flex min-h-0 flex-1 items-center justify-center overflow-hidden rounded-[26px]"
      >
        {hasWebGL ? (
          <Suspense fallback={null}>
            <LazyMeshGradient
              colors={shaderColors}
              speed={reducedMotion ? 0 : 0.24}
              distortion={0.45}
              swirl={0.22}
              className="pointer-events-none absolute inset-0 size-full opacity-75"
            />
          </Suspense>
        ) : (
          <div
            aria-hidden="true"
            className="pointer-events-none absolute inset-0 opacity-70"
            style={{
              background:
                "radial-gradient(circle at 35% 40%, var(--ambient-1), transparent 55%), radial-gradient(circle at 68% 60%, var(--ambient-2), transparent 55%)",
            }}
          />
        )}

        <div className="jade-glass-strong relative z-10 mx-6 flex max-w-sm flex-col items-center gap-3 rounded-3xl px-7 py-6 text-center">
          <h2 className="text-[17px] font-semibold tracking-[-0.02em] text-foreground">{gCopy.emptyTitle}</h2>
          <p className="text-[13.5px] leading-relaxed text-muted-foreground">{gCopy.emptyDesc}</p>
          <Button
            render={<Link to={paths.settings} />}
            nativeButton={false}
            size="sm"
            className="pressable mt-1 rounded-full px-5 no-underline"
          >
            {gCopy.goSettings}
          </Button>
        </div>
      </div>
    );
  }

  return (
    <div
      ref={containerRef}
      className="jade-glass-canvas relative min-h-0 flex-1 overflow-hidden rounded-[26px] select-none"
    >
      <div className="absolute top-4 left-4 z-10 flex flex-wrap items-center gap-2">
        <label className="jade-glass flex h-9 w-56 items-center gap-2 rounded-full px-3.5 transition-[width,border-color] duration-200 focus-within:w-64 focus-within:border-primary">
          <Search className="size-3.5 shrink-0 text-muted-foreground" aria-hidden="true" />
          <input
            type="search"
            value={searchQuery}
            onChange={(e) => setSearchQuery(e.target.value)}
            placeholder={gCopy.searchPlaceholder}
            aria-label={gCopy.searchPlaceholder}
            className="w-full bg-transparent text-[13px] text-foreground outline-none placeholder:text-muted-foreground"
          />
        </label>

        <div
          className="jade-glass inline-flex h-9 items-center gap-1 rounded-full p-1"
          role="group"
          aria-label={gCopy.filterLabel}
        >
          <FilterToggleChip active={showOrphans} onClick={() => setShowOrphans((v) => !v)}>
            {gCopy.showOrphans}
          </FilterToggleChip>
          <FilterToggleChip active={showPaused} onClick={() => setShowPaused((v) => !v)}>
            {gCopy.showPaused}
          </FilterToggleChip>
        </div>
      </div>

      <svg
        ref={svgRef}
        role="group"
        aria-label={gCopy.canvasLabel}
        className="block size-full cursor-grab active:cursor-grabbing"
        onPointerDown={(ev) => {
          if (dragRef.current) return;
          panRef.current = {
            pointerId: ev.pointerId,
            startX: ev.clientX,
            startY: ev.clientY,
            baseX: camTargetRef.current.x,
            baseY: camTargetRef.current.y,
            moved: false,
          };
          try {
            svgRef.current?.setPointerCapture?.(ev.pointerId);
          } catch {
            // Ignore environments without pointer capture.
          }
        }}
        onPointerMove={(ev) => {
          const drag = dragRef.current;
          if (drag) {
            const dist = Math.hypot(ev.clientX - drag.startX, ev.clientY - drag.startY);
            if (!drag.moved) {
              if (dist < DRAG_DEADZONE_PX) return;
              drag.moved = true;
              const startPos = posOf(drag.node);
              drag.node.fx = startPos.x;
              drag.node.fy = startPos.y;
              simRef.current?.alphaTarget(0.22).restart();
            }
            const pt = screenToWorld(ev.clientX, ev.clientY);
            drag.node.fx = pt.x;
            drag.node.fy = pt.y;
            return;
          }
          const pan = panRef.current;
          if (!pan) return;
          const dx = ev.clientX - pan.startX;
          const dy = ev.clientY - pan.startY;
          if (Math.abs(dx) > DRAG_DEADZONE_PX || Math.abs(dy) > DRAG_DEADZONE_PX) {
            pan.moved = true;
          }
          camTargetRef.current.x = pan.baseX + dx;
          camTargetRef.current.y = pan.baseY + dy;
          kickCamera();
        }}
        onPointerUp={() => {
          if (dragRef.current) {
            finishDrag(true);
            return;
          }
          if (panRef.current) {
            finishPan(true);
          }
        }}
        onPointerCancel={() => {
          finishDrag(false);
          finishPan(false);
        }}
      >
        <defs>
          <radialGradient id="jade-cluster-grad" cx="50%" cy="50%" r="50%">
            <stop offset="0%" stopColor="var(--cluster-ws)" stopOpacity="1" />
            <stop offset="100%" stopColor="var(--cluster-ws)" stopOpacity="0" />
          </radialGradient>

          <radialGradient id="jade-page-gem" cx="32%" cy="28%" r="70%">
            <stop offset="0%" stopColor="rgba(255,255,255,0.68)" />
            <stop offset="38%" stopColor="var(--node-page)" />
            <stop offset="100%" stopColor="color-mix(in oklab, var(--node-page) 82%, black)" />
          </radialGradient>

          <radialGradient id="jade-orphan-gem" cx="32%" cy="28%" r="70%">
            <stop offset="0%" stopColor="rgba(255,255,255,0.52)" />
            <stop offset="45%" stopColor="var(--node-orphan)" />
            <stop offset="100%" stopColor="color-mix(in oklab, var(--node-orphan) 78%, black)" />
          </radialGradient>

          <linearGradient id="jade-edge-ws-page" x1="0%" y1="0%" x2="100%" y2="0%">
            <stop offset="0%" stopColor="var(--node-ws)" />
            <stop offset="100%" stopColor="var(--node-page)" />
          </linearGradient>

          <filter id="jade-node-glow" x="-40%" y="-40%" width="180%" height="180%">
            <feGaussianBlur stdDeviation="5" result="blur" />
            <feMerge>
              <feMergeNode in="blur" />
              <feMergeNode in="SourceGraphic" />
            </feMerge>
          </filter>
        </defs>

        <g
          transform={`translate(${viewportSize.width / 2 + camera.x}, ${viewportSize.height / 2 + camera.y}) scale(${camera.k})`}
        >
          <g pointerEvents="none">
            {clusterAuras.map((aura) => (
              <circle key={aura.id} cx={aura.cx} cy={aura.cy} r={aura.r} fill="url(#jade-cluster-grad)" />
            ))}
          </g>

          <g>
            {visibleLinks.map((link) => {
              const s = posOf(link.source);
              const t = posOf(link.target);
              const mx = (s.x + t.x) / 2;
              const my = (s.y + t.y) / 2;
              const dx = t.x - s.x;
              const dy = t.y - s.y;
              const cx = mx - dy * 0.08;
              const cy = my + dx * 0.08;
              const d = `M ${s.x.toFixed(1)} ${s.y.toFixed(1)} Q ${cx.toFixed(1)} ${cy.toFixed(1)} ${t.x.toFixed(1)} ${t.y.toFixed(1)}`;

              const isConnected = Boolean(
                focusId && (link.source.data.id === focusId || link.target.data.id === focusId),
              );
              const baseOpacity = queryNeedle ? 0.14 : focusId ? (isConnected ? 0.92 : 0.08) : 0.65;
              const stroke = isConnected ? "url(#jade-edge-ws-page)" : "var(--edge-stroke)";

              return (
                <g key={link.id}>
                  <path
                    d={d}
                    fill="none"
                    stroke={stroke}
                    strokeWidth={isConnected ? 2.1 : 1.3}
                    strokeLinecap="round"
                    opacity={baseOpacity}
                    style={{ transition: "opacity 200ms ease, stroke-width 200ms ease" }}
                  />
                  {isConnected && (
                    <path
                      d={d}
                      fill="none"
                      stroke="var(--edge-active)"
                      strokeWidth={2.4}
                      strokeLinecap="round"
                      className="graph-flow-edge"
                      opacity={0.95}
                    />
                  )}
                </g>
              );
            })}
          </g>

          <g>
            {visibleNodes.map((node) => {
              const isWs = node.data.kind === "workstream";
              const isSelected = node.data.id === selectedId;
              const isHovered = node.data.id === hoveredId;
              const isMatch =
                queryNeedle.length > 0 &&
                (node.data.title.toLowerCase().includes(queryNeedle) ||
                  node.data.slug.toLowerCase().includes(queryNeedle) ||
                  node.data.summary.toLowerCase().includes(queryNeedle));

              let opacity = 1;
              if (queryNeedle) {
                opacity = isMatch ? 1 : 0.18;
              } else if (focusId) {
                const isSelf = node.data.id === focusId;
                const isNeighbor = adjacency.get(focusId)?.has(node.data.id) ?? false;
                opacity = isSelf || isNeighbor ? 1 : 0.2;
              }

              const boosted = isSelected || isHovered || isMatch;
              const pos = posOf(node);
              const nodeAria = `${isWs ? gCopy.kindWorkstream : gCopy.kindPage}: ${node.data.title}`;

              return (
                <g
                  key={node.data.id}
                  role="button"
                  tabIndex={0}
                  aria-label={nodeAria}
                  transform={`translate(${pos.x.toFixed(1)}, ${pos.y.toFixed(1)})`}
                  opacity={opacity}
                  style={{ cursor: "pointer", transition: "opacity 200ms ease" }}
                  onMouseEnter={() => onHover(node.data.id)}
                  onMouseLeave={() => onHover(null)}
                  onFocus={() => onHover(node.data.id)}
                  onBlur={() => onHover(null)}
                  onKeyDown={(ev) => {
                    if (ev.key === "Enter" || ev.key === " ") {
                      ev.preventDefault();
                      onSelect(node.data.id);
                    }
                  }}
                  onPointerDown={(ev) => {
                    ev.stopPropagation();
                    dragRef.current = {
                      node,
                      pointerId: ev.pointerId,
                      startX: ev.clientX,
                      startY: ev.clientY,
                      moved: false,
                    };
                    try {
                      svgRef.current?.setPointerCapture?.(ev.pointerId);
                    } catch {
                      // Ignore environments without pointer capture.
                    }
                  }}
                >
                  {isWs ? (
                    <WorkstreamStarNode
                      node={node}
                      selected={isSelected}
                      boosted={boosted}
                      isDark={resolved === "dark"}
                    />
                  ) : (
                    <PageGemNode node={node} selected={isSelected} boosted={boosted} />
                  )}
                </g>
              );
            })}
          </g>
        </g>
      </svg>

      <div className="jade-glass absolute bottom-4 left-4 z-10 inline-flex h-9 items-center gap-0.5 rounded-full p-1">
        <m.button
          type="button"
          whileTap={{ scale: 0.9 }}
          transition={JELLY_SPRING}
          onClick={() => zoomBy(1.22)}
          aria-label={gCopy.zoomIn}
          title={gCopy.zoomIn}
          className="inline-flex size-7 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground"
        >
          <Plus className="size-3.5" aria-hidden="true" />
        </m.button>
        <m.button
          type="button"
          whileTap={{ scale: 0.9 }}
          transition={JELLY_SPRING}
          onClick={() => zoomBy(0.82)}
          aria-label={gCopy.zoomOut}
          title={gCopy.zoomOut}
          className="inline-flex size-7 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground"
        >
          <Minus className="size-3.5" aria-hidden="true" />
        </m.button>
        <m.button
          type="button"
          whileTap={{ scale: 0.9 }}
          transition={JELLY_SPRING}
          onClick={resetCamera}
          aria-label={gCopy.resetView}
          title={gCopy.resetView}
          className="inline-flex size-7 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground"
        >
          <LocateFixed className="size-3.5" aria-hidden="true" />
        </m.button>
      </div>

      <div className="jade-glass pointer-events-none absolute right-4 bottom-4 z-10 inline-flex items-center gap-3 rounded-full px-3.5 py-1.5 text-[11.5px] font-medium text-muted-foreground">
        <span className="inline-flex items-center gap-1.5">
          <span className="size-2 rounded-full" style={{ background: "var(--node-ws)" }} />
          {gCopy.legendWorkstream}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span className="size-2 rounded-full" style={{ background: "var(--node-page)" }} />
          {gCopy.legendPage}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span className="size-2 rounded-full" style={{ background: "var(--node-orphan)" }} />
          {gCopy.legendOrphan}
        </span>
      </div>
    </div>
  );
}

function WorkstreamStarNode({
  node,
  selected,
  boosted,
  isDark,
}: {
  readonly node: SimNode;
  readonly selected: boolean;
  readonly boosted: boolean;
  readonly isDark: boolean;
}) {
  const paused = node.data.status !== "active";
  const w = node.pillWidth;
  const h = 34;
  const x = -w / 2;
  const y = -h / 2;
  const accent = paused ? "var(--node-ws-paused)" : "var(--node-ws)";
  const bg = isDark ? "rgba(26, 36, 54, 0.88)" : "rgba(252, 254, 255, 0.92)";
  const border = selected
    ? accent
    : paused
      ? "var(--node-ws-paused)"
      : isDark
        ? "rgba(130, 175, 255, 0.42)"
        : "rgba(65, 130, 240, 0.34)";

  return (
    <g
      transform={boosted ? "scale(1.07)" : "scale(1)"}
      style={{ transition: "transform 280ms cubic-bezier(0.34, 1.56, 0.64, 1)" }}
    >
      <rect
        x={x - 5}
        y={y - 5}
        width={w + 10}
        height={h + 10}
        rx={22}
        fill="var(--node-ws-ring)"
        opacity={selected ? 0.95 : paused ? 0.2 : 0.45}
        filter={selected ? "url(#jade-node-glow)" : undefined}
      />
      <rect
        x={x}
        y={y}
        width={w}
        height={h}
        rx={17}
        fill={bg}
        stroke={border}
        strokeWidth={selected ? 2.2 : 1.3}
        strokeDasharray={paused ? "4 3" : undefined}
      />
      <line
        x1={x + 14}
        y1={y + 1.5}
        x2={x + w - 14}
        y2={y + 1.5}
        stroke={isDark ? "rgba(255,255,255,0.18)" : "rgba(255,255,255,0.9)"}
        strokeWidth={1}
        strokeLinecap="round"
      />
      <circle cx={x + 14} cy={0} r={3.5} fill={accent} />
      <g
        transform={`translate(${x + 27}, 0)`}
        fill="none"
        stroke={accent}
        strokeWidth={1.5}
        strokeLinecap="round"
        strokeLinejoin="round"
        opacity={0.85}
        pointerEvents="none"
      >
        <path d="M 0 -4.8 5.2 -2 0 0.8 -5.2 -2 Z" />
        <path d="M -5.2 1.2 0 4 5.2 1.2" />
      </g>
      <text
        x={x + 38}
        y={4}
        fill="var(--foreground)"
        fontSize={12.5}
        fontWeight={650}
        letterSpacing="-0.015em"
        pointerEvents="none"
      >
        {node.data.title.length > 16 ? `${node.data.title.slice(0, 15)}…` : node.data.title}
      </text>
      {node.degree > 0 && (
        <g transform={`translate(${x + w - 17}, 0)`}>
          <circle r={9} fill={accent} opacity={0.16} />
          <text y={3.5} textAnchor="middle" fill={accent} fontSize={10} fontWeight={650} pointerEvents="none">
            {node.degree}
          </text>
        </g>
      )}
    </g>
  );
}

function PageGemNode({
  node,
  selected,
  boosted,
}: {
  readonly node: SimNode;
  readonly selected: boolean;
  readonly boosted: boolean;
}) {
  const r = Math.min(15, 10 + node.degree * 0.9);
  const isHub = node.degree >= 3;

  return (
    <g>
      {isHub && (
        <circle
          r={r + 7.5}
          fill="none"
          stroke="var(--node-page)"
          strokeWidth={1}
          strokeDasharray="2.5 3.5"
          opacity={boosted ? 0.72 : 0.34}
        />
      )}
      <circle
        r={r + 5.5}
        fill="var(--node-page-ring)"
        opacity={selected ? 1 : boosted ? 0.85 : 0.42}
        filter={selected ? "url(#jade-node-glow)" : undefined}
        transform={boosted ? "scale(1.2)" : "scale(1)"}
        style={{ transition: "transform 280ms cubic-bezier(0.34, 1.56, 0.64, 1)" }}
      />
      <circle
        r={r}
        fill={node.isOrphan ? "url(#jade-orphan-gem)" : "url(#jade-page-gem)"}
        stroke={selected ? "rgba(255,255,255,0.92)" : "rgba(255,255,255,0.45)"}
        strokeWidth={selected ? 2.4 : 1.1}
        transform={boosted ? "scale(1.14)" : "scale(1)"}
        style={{ transition: "transform 280ms cubic-bezier(0.34, 1.56, 0.64, 1)" }}
      />
      <rect
        x={-3.5}
        y={-4.2}
        width={7}
        height={8.4}
        rx={1.4}
        fill="none"
        stroke="rgba(255,255,255,0.88)"
        strokeWidth={1.15}
        pointerEvents="none"
      />
      <line x1={-1.6} y1={-1} x2={1.6} y2={-1} stroke="rgba(255,255,255,0.85)" strokeWidth={1} pointerEvents="none" />
      <line x1={-1.6} y1={1.6} x2={1.2} y2={1.6} stroke="rgba(255,255,255,0.85)" strokeWidth={1} pointerEvents="none" />
      <text
        y={r + 16}
        textAnchor="middle"
        fill="var(--foreground)"
        fontSize={11.5}
        fontWeight={boosted ? 620 : 520}
        opacity={boosted ? 1 : 0.78}
        pointerEvents="none"
      >
        {node.data.title.length > 22 ? `${node.data.title.slice(0, 21)}…` : node.data.title}
      </text>
    </g>
  );
}

function FilterToggleChip({
  active,
  onClick,
  children,
}: {
  readonly active: boolean;
  readonly onClick: () => void;
  readonly children: string;
}) {
  return (
    <button
      type="button"
      aria-pressed={active}
      onClick={onClick}
      className={cn(
        "pressable h-7 rounded-full px-3 text-[12px] font-medium transition-colors",
        active ? "jade-pill-active text-foreground" : "text-muted-foreground hover:text-foreground",
      )}
    >
      {children}
    </button>
  );
}
