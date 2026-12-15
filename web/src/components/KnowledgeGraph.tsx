import { LocateFixed, Minus, Orbit, Plus, Search, Sparkles } from "lucide-react";
import * as m from "motion/react-m";
import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router";
import type { components } from "@/api/schema";
import { InteractiveDotGrid } from "@/components/InteractiveDotGrid";
import type { Starfield3DHandle, StarfieldLayoutMode } from "@/components/Starfield3DCanvas";
import { Button } from "@/components/ui/button";
import { TooltipHint } from "@/components/ui/tooltip";
import { clientDisplayName, copy } from "@/copy";
import { JELLY_SPRING, NAV_PILL_SPRING } from "@/lib/motion";
import { paths } from "@/lib/routes";
import { usePrefersReducedMotion, useTheme } from "@/lib/theme";
import { cn } from "@/lib/utils";

export type GraphNodeData = components["schemas"]["GraphNode"];
type GraphEdgeData = components["schemas"]["GraphEdge"];

interface KnowledgeGraphProps {
  readonly active?: boolean;
  readonly totalNodes: number;
  readonly nodes: readonly GraphNodeData[];
  readonly edges: readonly GraphEdgeData[];
  readonly adjacency: ReadonlyMap<string, ReadonlySet<string>>;
  readonly showOrphans: boolean;
  readonly showPaused: boolean;
  readonly showRaw: boolean;
  readonly onToggleOrphans: () => void;
  readonly onTogglePaused: () => void;
  readonly onToggleRaw: () => void;
  readonly selectedId: string | null;
  readonly hoveredId: string | null;
  readonly hoveredClient: string | null;
  readonly focusNonce: number;
  readonly onSelect: (id: string | null) => void;
  readonly onHover: (id: string | null) => void;
}

const gCopy = copy.overview.graph;

const LAYOUT_OPTIONS: ReadonlyArray<{ readonly id: StarfieldLayoutMode; readonly label: string }> = [
  { id: "constellation", label: gCopy.layoutConstellation },
  { id: "sphere", label: gCopy.layoutSphere },
  { id: "layered", label: gCopy.layoutLayered },
];

const LazyMeshGradient = lazy(() =>
  import("@paper-design/shaders-react").then((mod) => ({ default: mod.MeshGradient })),
);

const LazyStarfield3D = lazy(() =>
  import("@/components/Starfield3DCanvas").then((mod) => ({ default: mod.Starfield3DCanvas })),
);

function supportsWebGL2(): boolean {
  if (typeof document === "undefined" || typeof WebGL2RenderingContext === "undefined") return false;
  try {
    const canvas = document.createElement("canvas");
    const gl = canvas.getContext("webgl2");
    if (!gl) return false;
    gl.getExtension("WEBGL_lose_context")?.loseContext();
    return true;
  } catch {
    return false;
  }
}

const STARFIELD_MOTION_STORAGE_KEY = "tacit-starfield-motion";

function readStarfieldMotionPreference(): boolean {
  try {
    return window.localStorage.getItem(STARFIELD_MOTION_STORAGE_KEY) === "on";
  } catch {
    return false;
  }
}

function saveStarfieldMotionPreference(enabled: boolean): void {
  try {
    window.localStorage.setItem(STARFIELD_MOTION_STORAGE_KEY, enabled ? "on" : "off");
  } catch {
    // Ignore storage errors in restricted browsing contexts.
  }
}

function nodeDotColor(node: GraphNodeData, degree: number): string {
  if (node.kind === "workstream") {
    return node.status === "active" ? "var(--node-ws)" : "var(--node-ws-paused)";
  }
  if (node.kind === "raw") {
    return "var(--node-raw)";
  }
  return degree === 0 ? "var(--node-orphan)" : "var(--node-page)";
}

export function KnowledgeGraph({
  active = true,
  totalNodes,
  nodes,
  edges,
  adjacency,
  showOrphans,
  showPaused,
  showRaw,
  onToggleOrphans,
  onTogglePaused,
  onToggleRaw,
  selectedId,
  hoveredId,
  hoveredClient,
  focusNonce,
  onSelect,
  onHover,
}: KnowledgeGraphProps) {
  const { resolved } = useTheme();
  const isDark = resolved === "dark";
  const reducedMotion = usePrefersReducedMotion();
  const hasWebGL = useMemo(() => supportsWebGL2(), []);
  const [dotGridFailed, setDotGridFailed] = useState(false);

  const [searchQuery, setSearchQuery] = useState("");
  const [layoutMode, setLayoutMode] = useState<StarfieldLayoutMode>("constellation");
  const [starfieldMotion, setStarfieldMotion] = useState<boolean>(() => readStarfieldMotionPreference());
  const [autoRotate, setAutoRotate] = useState(false);
  const [viewportSize, setViewportSize] = useState({ width: 860, height: 620 });

  const ambientMotion = starfieldMotion && !reducedMotion;

  function toggleStarfieldMotion() {
    const next = !starfieldMotion;
    setStarfieldMotion(next);
    saveStarfieldMotionPreference(next);
    if (!next) {
      setAutoRotate(false);
    }
  }

  function toggleAutoRotate() {
    const next = !autoRotate;
    setAutoRotate(next);
    if (next && !starfieldMotion) {
      setStarfieldMotion(true);
      saveStarfieldMotionPreference(true);
    }
  }

  const containerRef = useRef<HTMLDivElement>(null);
  const starfieldRef = useRef<Starfield3DHandle>(null);
  const hoverTipRef = useRef<HTMLDivElement>(null);
  const pointerPosRef = useRef({ x: 0, y: 0 });
  const pointerInsideRef = useRef(false);

  const handleDotFallback = useCallback(() => {
    setDotGridFailed(true);
  }, []);

  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    const update = () => {
      const width = el.clientWidth;
      const height = el.clientHeight;
      if (width > 0 && height > 0) {
        setViewportSize((prev) => (prev.width === width && prev.height === height ? prev : { width, height }));
      }
    };
    update();
    if (typeof ResizeObserver === "undefined") return;
    const ro = new ResizeObserver(update);
    ro.observe(el);
    return () => ro.disconnect();
  }, [active]);

  const hoveredNode = useMemo(
    () => (hoveredId ? (nodes.find((n) => n.id === hoveredId) ?? null) : null),
    [hoveredId, nodes],
  );

  // Sync floating hover pill position imperatively so pointer motion stays zero-rerender.
  const positionHoverTip = useCallback((x: number, y: number, anchorToStar = false) => {
    const tip = hoverTipRef.current;
    const box = containerRef.current;
    if (!tip || !box) return;
    if (anchorToStar && (x < 0 || y < 0 || x > box.clientWidth || y > box.clientHeight)) {
      tip.style.opacity = "0";
      return;
    }
    const tipW = tip.offsetWidth || 160;
    const tipH = tip.offsetHeight || 32;
    const maxX = Math.max(12, box.clientWidth - tipW - 12);
    const maxY = Math.max(12, box.clientHeight - tipH - 12);
    const rawX = x + 16;
    const rawY = anchorToStar ? y - tipH - 10 : y + 14;
    const tx = Math.min(maxX, Math.max(12, rawX));
    const ty = Math.min(maxY, Math.max(12, rawY));
    tip.style.opacity = "1";
    tip.style.transform = `translate3d(${tx}px, ${ty}px, 0)`;
  }, []);

  useEffect(() => {
    if (!hoveredNode) return;
    if (pointerInsideRef.current) {
      positionHoverTip(pointerPosRef.current.x, pointerPosRef.current.y, false);
      return;
    }
    const coords = starfieldRef.current?.getNodeScreenCoords(hoveredNode.id);
    if (coords) {
      positionHoverTip(coords.x, coords.y, true);
    } else if (hoverTipRef.current) {
      hoverTipRef.current.style.opacity = "0";
    }
  }, [hoveredNode, positionHoverTip]);

  const useLiveDotGrid = hasWebGL && !dotGridFailed && ambientMotion;

  if (totalNodes === 0) {
    const shaderColors = isDark
      ? ["#0d1424", "#182e52", "#262250", "#17203d"]
      : ["#eef4fc", "#cfe2fb", "#dfd8fb", "#e8e4fb"];

    return (
      <div
        ref={containerRef}
        className="jade-glass-canvas relative flex min-h-0 flex-1 items-center justify-center overflow-hidden rounded-[26px]"
      >
        {hasWebGL ? (
          <Suspense fallback={null}>
            <LazyMeshGradient
              colors={shaderColors}
              speed={reducedMotion || !active ? 0 : 0.24}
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
      role="group"
      aria-label={gCopy.canvasLabel}
      onPointerEnter={() => {
        pointerInsideRef.current = true;
      }}
      onPointerLeave={() => {
        pointerInsideRef.current = false;
      }}
      onPointerMove={(ev) => {
        const rect = containerRef.current?.getBoundingClientRect();
        if (!rect) return;
        pointerInsideRef.current = true;
        const x = ev.clientX - rect.left;
        const y = ev.clientY - rect.top;
        pointerPosRef.current = { x, y };
        if (hoverTipRef.current) {
          positionHoverTip(x, y, false);
        }
      }}
      className={cn(
        "relative min-h-0 flex-1 overflow-hidden rounded-[26px] select-none",
        useLiveDotGrid ? "jade-glass-canvas-live" : "jade-glass-canvas",
      )}
    >
      {useLiveDotGrid && (
        <InteractiveDotGrid
          containerRef={containerRef}
          active={active}
          isDark={isDark}
          reducedMotion={reducedMotion}
          onFallback={handleDotFallback}
        />
      )}

      <div className="absolute top-4 left-4 z-10 flex flex-wrap items-center gap-2">
        <label className="jade-glass flex h-9 w-60 items-center gap-2 rounded-full px-3.5 transition-[width,border-color] duration-200 focus-within:w-72 focus-within:border-primary">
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
          <FilterToggleChip active={showOrphans} onClick={onToggleOrphans}>
            {gCopy.showOrphans}
          </FilterToggleChip>
          <FilterToggleChip active={showPaused} onClick={onTogglePaused}>
            {gCopy.showPaused}
          </FilterToggleChip>
          <FilterToggleChip active={showRaw} onClick={onToggleRaw}>
            {gCopy.showRaw}
          </FilterToggleChip>
        </div>
      </div>

      {hasWebGL ? (
        <Suspense fallback={null}>
          <LazyStarfield3D
            ref={starfieldRef}
            active={active}
            ambientMotion={ambientMotion}
            nodes={nodes}
            edges={edges}
            adjacency={adjacency}
            layoutMode={layoutMode}
            autoRotate={autoRotate}
            selectedId={selectedId}
            hoveredId={hoveredId}
            hoveredClient={hoveredClient}
            searchQuery={searchQuery}
            focusNonce={focusNonce}
            isDark={isDark}
            reducedMotion={reducedMotion}
            width={viewportSize.width}
            height={viewportSize.height}
            onSelect={onSelect}
            onHover={onHover}
          />
        </Suspense>
      ) : (
        <div className="relative z-[1] flex size-full flex-wrap content-center items-center justify-center gap-2 overflow-y-auto p-16">
          {nodes.map((node) => {
            const degree = adjacency.get(node.id)?.size ?? 0;
            const kindLabel =
              node.kind === "workstream" ? gCopy.kindWorkstream : node.kind === "raw" ? gCopy.kindRaw : gCopy.kindPage;
            return (
              <button
                key={node.id}
                type="button"
                aria-label={`${kindLabel}: ${node.title}`}
                onClick={() => onSelect(node.id)}
                onMouseEnter={() => onHover(node.id)}
                onMouseLeave={() => onHover(null)}
                className={cn(
                  "jade-glass pressable inline-flex items-center gap-2 rounded-full px-3 py-1.5 text-xs font-medium text-foreground",
                  selectedId === node.id && "ring-2 ring-primary",
                )}
              >
                <span
                  aria-hidden="true"
                  className="size-2 rounded-full"
                  style={{ background: nodeDotColor(node, degree) }}
                />
                <span>{node.title}</span>
              </button>
            );
          })}
        </div>
      )}

      {/* On-demand jade hover badge (zero permanent labels inside the starfield) */}
      {hoveredNode && (
        <div
          ref={hoverTipRef}
          aria-hidden="true"
          className="jade-glass-strong pointer-events-none absolute top-0 left-0 z-20 inline-flex max-w-[260px] items-center gap-2 rounded-full px-3 py-1.5 text-xs font-medium text-foreground"
        >
          <span
            className="size-2 shrink-0 rounded-full"
            style={{ background: nodeDotColor(hoveredNode, adjacency.get(hoveredNode.id)?.size ?? 0) }}
          />
          <span className="truncate">{hoveredNode.title}</span>
          {hoveredNode.kind === "raw" && hoveredNode.client && (
            <span className="shrink-0 font-mono text-[10.5px] text-muted-foreground">
              {clientDisplayName(hoveredNode.client)}
            </span>
          )}
        </div>
      )}

      <div className="jade-glass absolute bottom-4 left-1/2 z-10 inline-flex h-10 -translate-x-1/2 items-center gap-1.5 rounded-full px-1.5">
        <div role="group" aria-label={gCopy.layoutLabel} className="inline-flex items-center gap-0.5">
          {LAYOUT_OPTIONS.map((opt) => {
            const active = layoutMode === opt.id;
            return (
              <button
                key={opt.id}
                type="button"
                aria-pressed={active}
                onClick={() => setLayoutMode(opt.id)}
                className={cn(
                  "relative flex h-7 items-center rounded-full px-3 text-[12px] whitespace-nowrap transition-colors",
                  active ? "font-semibold text-foreground" : "font-medium text-muted-foreground hover:text-foreground",
                )}
              >
                {active && (
                  <m.span
                    layoutId="starfield-layout-pill"
                    transition={NAV_PILL_SPRING}
                    aria-hidden="true"
                    className="jade-pill-active pointer-events-none absolute inset-0 z-0 rounded-full"
                  />
                )}
                <span className="relative z-10">{opt.label}</span>
              </button>
            );
          })}
        </div>

        <span aria-hidden="true" className="h-4 w-px bg-border/75" />

        <div className="inline-flex items-center gap-0.5">
          <TooltipHint content={ambientMotion ? gCopy.ambientMotionOn : gCopy.ambientMotionOff} side="top">
            <m.button
              type="button"
              aria-pressed={ambientMotion}
              disabled={reducedMotion}
              whileTap={reducedMotion ? undefined : { scale: 0.93 }}
              transition={JELLY_SPRING}
              onClick={toggleStarfieldMotion}
              className={cn(
                "inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-[12px] font-medium whitespace-nowrap transition-colors disabled:opacity-45",
                ambientMotion ? "jade-pill-active text-foreground" : "text-muted-foreground hover:text-foreground",
              )}
            >
              <Sparkles className="size-3.5" aria-hidden="true" />
              <span>{gCopy.ambientMotion}</span>
            </m.button>
          </TooltipHint>

          <TooltipHint content={autoRotate && ambientMotion ? gCopy.autoRotateOn : gCopy.autoRotateOff} side="top">
            <m.button
              type="button"
              aria-pressed={autoRotate && ambientMotion}
              disabled={reducedMotion}
              whileTap={reducedMotion ? undefined : { scale: 0.93 }}
              transition={JELLY_SPRING}
              onClick={toggleAutoRotate}
              className={cn(
                "inline-flex h-7 items-center gap-1.5 rounded-full px-2.5 text-[12px] font-medium whitespace-nowrap transition-colors disabled:opacity-45",
                autoRotate && ambientMotion
                  ? "jade-pill-active text-foreground"
                  : "text-muted-foreground hover:text-foreground",
              )}
            >
              <Orbit className="size-3.5" aria-hidden="true" />
              <span>{gCopy.autoRotate}</span>
            </m.button>
          </TooltipHint>
        </div>

        <span aria-hidden="true" className="h-4 w-px bg-border/75" />

        <div className="inline-flex items-center gap-0.5">
          <TooltipHint content={gCopy.zoomOut} side="top">
            <m.button
              type="button"
              whileTap={{ scale: 0.9 }}
              transition={JELLY_SPRING}
              onClick={() => starfieldRef.current?.zoomBy(0.8)}
              aria-label={gCopy.zoomOut}
              className="inline-flex size-7 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground"
            >
              <Minus className="size-3.5" aria-hidden="true" />
            </m.button>
          </TooltipHint>
          <TooltipHint content={gCopy.zoomIn} side="top">
            <m.button
              type="button"
              whileTap={{ scale: 0.9 }}
              transition={JELLY_SPRING}
              onClick={() => starfieldRef.current?.zoomBy(1.24)}
              aria-label={gCopy.zoomIn}
              className="inline-flex size-7 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground"
            >
              <Plus className="size-3.5" aria-hidden="true" />
            </m.button>
          </TooltipHint>
          <TooltipHint content={gCopy.resetView} side="top">
            <m.button
              type="button"
              whileTap={{ scale: 0.9 }}
              transition={JELLY_SPRING}
              onClick={() => starfieldRef.current?.resetView()}
              aria-label={gCopy.resetView}
              className="inline-flex size-7 items-center justify-center rounded-full text-muted-foreground transition-colors hover:bg-muted/70 hover:text-foreground"
            >
              <LocateFixed className="size-3.5" aria-hidden="true" />
            </m.button>
          </TooltipHint>
        </div>
      </div>
    </div>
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
