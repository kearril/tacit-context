import ForceGraph3D, { type ForceGraph3DInstance, type LinkObject, type NodeObject } from "3d-force-graph";
import { forwardRef, useEffect, useImperativeHandle, useRef } from "react";
import * as THREE from "three";
import type { components } from "@/api/schema";

type GraphNodeData = components["schemas"]["GraphNode"];
type GraphEdgeData = components["schemas"]["GraphEdge"];

export type StarfieldLayoutMode = "constellation" | "sphere" | "layered";

interface StarNode extends NodeObject {
  readonly id: string;
  readonly colorIndex: number;
  data: GraphNodeData;
  degree: number;
  isOrphan: boolean;
  starScale: number;
  x?: number;
  y?: number;
  z?: number;
  fx?: number;
  fy?: number;
  fz?: number;
}

interface StarLink extends LinkObject<StarNode> {
  readonly id: string;
  readonly sourceId: string;
  readonly targetId: string;
  readonly sourceColorIndex: number;
  readonly targetColorIndex: number;
  readonly phase: number;
  readonly involvesRaw: boolean;
  readonly involvesWs: boolean;
  source: string | StarNode;
  target: string | StarNode;
}

interface StarClusterBundle {
  readonly node: StarNode;
  readonly group: THREE.Group;
  readonly points: THREE.Points;
  readonly pointsGeo: THREE.BufferGeometry;
  readonly pointsMat: THREE.PointsMaterial;
  readonly particleMix: Float32Array;
  readonly flareSprite: THREE.Sprite;
  readonly flareMat: THREE.SpriteMaterial;
  readonly coreMat: THREE.SpriteMaterial;
  readonly baseFlareSize: number;
  readonly basePointSize: number;
  readonly phase: number;
  readonly spinSpeed: number;
  appliedDark: boolean;
  targetFlareOpacity: number;
}

interface StarRibbonUniforms {
  readonly u_start: { value: THREE.Vector3 };
  readonly u_end: { value: THREE.Vector3 };
  readonly u_resolution: { value: THREE.Vector2 };
  readonly u_time: { value: number };
  readonly u_phase: { value: number };
  readonly u_speed: { value: number };
  readonly u_dutySpan: { value: number };
  readonly u_baseWidth: { value: number };
  readonly u_pulseBoost: { value: number };
  readonly u_pulseActive: { value: number };
  readonly u_colorA: { value: THREE.Color };
  readonly u_colorB: { value: THREE.Color };
  readonly u_opacity: { value: number };
  readonly u_isDark: { value: number };
}

interface StarLineBundle {
  readonly link: StarLink;
  readonly material: THREE.ShaderMaterial;
  readonly uniforms: StarRibbonUniforms;
  appliedDark: boolean;
}

interface VisualHighlightContext {
  readonly isDark: boolean;
  readonly reducedMotion: boolean;
  readonly selectedId: string | null;
  readonly hoveredId: string | null;
  readonly focusId: string | null;
  readonly queryNeedle: string;
  readonly hasClientSpotlight: boolean;
  readonly clientHighlightedIds: ReadonlySet<string>;
  readonly anySpotlight: boolean;
  readonly adjacency: ReadonlyMap<string, ReadonlySet<string>>;
}

interface OrbitControlsLike {
  autoRotate: boolean;
  autoRotateSpeed: number;
  enableDamping: boolean;
  dampingFactor: number;
  rotateSpeed: number;
  zoomSpeed: number;
  minDistance: number;
  maxDistance: number;
  target: THREE.Vector3;
  update: () => void;
}

interface LinkForceLike {
  distance?: (accessor: (link: StarLink) => number) => LinkForceLike;
  strength?: (accessor: (link: StarLink) => number) => LinkForceLike;
}

interface ChargeForceLike {
  strength?: (accessor: (node: StarNode) => number) => ChargeForceLike;
  theta?: (value: number) => ChargeForceLike;
  distanceMax?: (value: number) => ChargeForceLike;
}

export interface Starfield3DHandle {
  zoomBy: (factor: number) => void;
  resetView: () => void;
  getNodeScreenCoords: (id: string) => { x: number; y: number } | null;
}

interface Starfield3DCanvasProps {
  readonly nodes: readonly GraphNodeData[];
  readonly edges: readonly GraphEdgeData[];
  readonly adjacency: ReadonlyMap<string, ReadonlySet<string>>;
  readonly layoutMode: StarfieldLayoutMode;
  readonly autoRotate: boolean;
  readonly selectedId: string | null;
  readonly hoveredId: string | null;
  readonly hoveredClient: string | null;
  readonly searchQuery: string;
  readonly focusNonce: number;
  readonly isDark: boolean;
  readonly reducedMotion: boolean;
  readonly width: number;
  readonly height: number;
  readonly onSelect: (id: string | null) => void;
  readonly onHover: (id: string | null) => void;
}

// Natural celestial spectral palette (deterministic per-star assignment)
const DARK_STAR_COLORS = [
  0x5cc8ff, // Sky sapphire
  0x7aa4ff, // Ice cobalt
  0xb98eff, // Moonlit violet
  0x4ae8ba, // Aurora mint
  0x96eb68, // Nebular lime
  0xffc15e, // Warm champagne gold
  0xff7aa8, // Rose nebula
  0xd6e6ff, // Starlight silver
] as const;

const LIGHT_STAR_COLORS = [
  0x2563eb, // Cobalt
  0x0891b2, // Cerulean teal
  0x7c3aed, // Royal violet
  0x059669, // Emerald
  0x65a30d, // Moss green
  0xd97706, // Amber gold
  0xdb2777, // Rose crimson
  0x4f46e5, // Indigo
] as const;

const RIBBON_VERTEX_SHADER = `
uniform vec3 u_start;
uniform vec3 u_end;
uniform vec2 u_resolution;
uniform float u_time;
uniform float u_phase;
uniform float u_speed;
uniform float u_dutySpan;
uniform float u_baseWidth;
uniform float u_pulseBoost;
uniform float u_pulseActive;

attribute float a_t;
attribute float a_side;

varying float v_t;
varying float v_side;
varying float v_pulse;
varying float v_depthFade;

void main() {
  vec4 clipA = projectionMatrix * modelViewMatrix * vec4(u_start, 1.0);
  vec4 clipB = projectionMatrix * modelViewMatrix * vec4(u_end, 1.0);

  // Clip segment against near plane in clip space so links crossing behind the camera never invert tangents
  const float NEAR_W = 0.05;
  if (clipA.w < NEAR_W && clipB.w < NEAR_W) {
    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
    v_t = a_t;
    v_side = a_side;
    v_pulse = 0.0;
    v_depthFade = 0.0;
    return;
  }

  vec4 cA = clipA;
  vec4 cB = clipB;
  if (cA.w < NEAR_W) {
    float frac = (NEAR_W - cA.w) / max(cB.w - cA.w, 0.0001);
    cA = mix(cA, cB, clamp(frac, 0.0, 1.0));
  } else if (cB.w < NEAR_W) {
    float frac = (NEAR_W - cB.w) / max(cA.w - cB.w, 0.0001);
    cB = mix(cB, cA, clamp(frac, 0.0, 1.0));
  }

  vec4 clipPos = mix(cA, cB, a_t);
  vec2 ndcA = cA.xy / cA.w;
  vec2 ndcB = cB.xy / cB.w;
  vec2 screenDir = (ndcB - ndcA) * u_resolution * 0.5;
  float segLen = length(screenDir);
  vec2 dir = segLen > 0.001 ? screenDir / segLen : vec2(1.0, 0.0);
  vec2 normal = vec2(-dir.y, dir.x);

  // Staggered intermittent meteor pulse: glides across [0, 1], then rests silently across [1, u_dutySpan)
  float pulse = 0.0;
  if (u_pulseActive > 0.001) {
    float span = max(u_dutySpan, 1.05);
    float head = mod(u_time * u_speed + u_phase * span, span);
    float delta = head - a_t;
    float wave = 0.0;
    if (delta >= 0.0 && delta < 0.44) {
      wave = exp(-delta * 10.5);
    } else if (delta < 0.0 && delta > -0.045) {
      wave = smoothstep(-0.045, 0.0, delta);
    }
    float endTaper = smoothstep(0.0, 0.055, a_t) * smoothstep(1.0, 0.945, a_t);
    pulse = wave * endTaper * u_pulseActive;
  }

  // Soft atmospheric 3D depth attenuation so distant links recede cleanly
  float depthFade = clamp(1.16 - smoothstep(210.0, 560.0, clipPos.w) * 0.72, 0.26, 1.0);

  // Hairline constellation filament swells gently only where the pulse glides through
  float pxHalfWidth = u_baseWidth * (0.82 + 0.18 * depthFade) * (1.0 + pulse * u_pulseBoost);
  vec2 offsetNdc = normal * a_side * (pxHalfWidth * 2.0 / max(u_resolution, vec2(1.0)));
  clipPos.xy += offsetNdc * clipPos.w;

  gl_Position = clipPos;
  v_t = a_t;
  v_side = a_side;
  v_pulse = pulse;
  v_depthFade = depthFade;
}
`;

const RIBBON_FRAGMENT_SHADER = `
uniform vec3 u_colorA;
uniform vec3 u_colorB;
uniform float u_opacity;
uniform float u_isDark;

varying float v_t;
varying float v_side;
varying float v_pulse;
varying float v_depthFade;

void main() {
  float dist = abs(v_side);
  float coreMask = exp(-dist * dist * 3.4);
  float edgeFade = 1.0 - smoothstep(0.32, 1.0, dist);
  float profile = mix(edgeFade, coreMask, 0.52);

  vec3 gradCol = mix(u_colorA, u_colorB, v_t);
  vec3 highlight = mix(gradCol * 1.12 + vec3(0.24), vec3(1.0), u_isDark * 0.8 + 0.14);
  vec3 col = mix(gradCol, highlight, clamp(v_pulse * 0.92, 0.0, 1.0));

  float alpha = (u_opacity + v_pulse * (1.0 - u_opacity) * 0.86) * profile * v_depthFade;
  if (alpha < 0.004) discard;
  gl_FragColor = vec4(col, alpha);
}
`;

function createRibbonGeometry(segments = 24): THREE.BufferGeometry {
  const vertexCount = (segments + 1) * 2;
  const positions = new Float32Array(vertexCount * 3);
  const tValues = new Float32Array(vertexCount);
  const sides = new Float32Array(vertexCount);
  const indices: number[] = [];

  for (let i = 0; i <= segments; i++) {
    const t = i / segments;
    const v0 = i * 2;
    const v1 = v0 + 1;
    tValues[v0] = t;
    tValues[v1] = t;
    sides[v0] = -1;
    sides[v1] = 1;
    if (i < segments) {
      indices.push(v0, v1, v0 + 2, v1, v1 + 2, v0 + 2);
    }
  }

  const geo = new THREE.BufferGeometry();
  geo.setAttribute("position", new THREE.BufferAttribute(positions, 3));
  geo.setAttribute("a_t", new THREE.BufferAttribute(tValues, 1));
  geo.setAttribute("a_side", new THREE.BufferAttribute(sides, 1));
  geo.setIndex(indices);
  return geo;
}

function hashString(text: string): number {
  let h = 2166136261;
  for (let i = 0; i < text.length; i++) {
    h ^= text.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  return h >>> 0;
}

function createSeededRng(seed: number): () => number {
  let s = seed >>> 0 || 1;
  return () => {
    s = (s + 0x6d2b79f5) | 0;
    let t = Math.imul(s ^ (s >>> 15), 1 | s);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function starHexFor(colorIndex: number, isDark: boolean): number {
  const palette = isDark ? DARK_STAR_COLORS : LIGHT_STAR_COLORS;
  return palette[colorIndex % palette.length] ?? palette[0];
}

function createSparkleTexture(): THREE.CanvasTexture {
  const size = 64;
  const canvas = document.createElement("canvas");
  canvas.width = size;
  canvas.height = size;
  const ctx = canvas.getContext("2d");
  if (ctx) {
    const c = size / 2;
    const grad = ctx.createRadialGradient(c, c, 0, c, c, c);
    grad.addColorStop(0, "rgba(255, 255, 255, 1)");
    grad.addColorStop(0.24, "rgba(255, 255, 255, 0.9)");
    grad.addColorStop(0.54, "rgba(255, 255, 255, 0.28)");
    grad.addColorStop(1, "rgba(255, 255, 255, 0)");
    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, size, size);
  }
  const tex = new THREE.CanvasTexture(canvas);
  tex.needsUpdate = true;
  return tex;
}

function createStarFlareTexture(): THREE.CanvasTexture {
  const size = 128;
  const canvas = document.createElement("canvas");
  canvas.width = size;
  canvas.height = size;
  const ctx = canvas.getContext("2d");
  if (ctx) {
    const c = size / 2;
    const halo = ctx.createRadialGradient(c, c, 0, c, c, c * 0.88);
    halo.addColorStop(0, "rgba(255, 255, 255, 1)");
    halo.addColorStop(0.16, "rgba(255, 255, 255, 0.72)");
    halo.addColorStop(0.45, "rgba(255, 255, 255, 0.16)");
    halo.addColorStop(1, "rgba(255, 255, 255, 0)");
    ctx.fillStyle = halo;
    ctx.fillRect(0, 0, size, size);

    const drawSpike = (horizontal: boolean) => {
      const grad = horizontal
        ? ctx.createLinearGradient(6, c, size - 6, c)
        : ctx.createLinearGradient(c, 6, c, size - 6);
      grad.addColorStop(0, "rgba(255, 255, 255, 0)");
      grad.addColorStop(0.42, "rgba(255, 255, 255, 0.35)");
      grad.addColorStop(0.5, "rgba(255, 255, 255, 0.92)");
      grad.addColorStop(0.58, "rgba(255, 255, 255, 0.35)");
      grad.addColorStop(1, "rgba(255, 255, 255, 0)");
      ctx.fillStyle = grad;
      if (horizontal) {
        ctx.fillRect(6, c - 1.1, size - 12, 2.2);
      } else {
        ctx.fillRect(c - 1.1, 6, 2.2, size - 12);
      }
    };
    drawSpike(true);
    drawSpike(false);
  }
  const tex = new THREE.CanvasTexture(canvas);
  tex.needsUpdate = true;
  return tex;
}

function fibonacciSpherePoint(index: number, total: number, radius: number): { x: number; y: number; z: number } {
  const safeTotal = Math.max(1, total);
  const y = 1 - ((index + 0.5) / safeTotal) * 2;
  const ring = Math.sqrt(Math.max(0, 1 - y * y));
  const theta = index * 2.399963229728653;
  return {
    x: Math.cos(theta) * ring * radius,
    y: y * radius,
    z: Math.sin(theta) * ring * radius,
  };
}

function phyllotaxisDiskPoint(
  index: number,
  total: number,
  maxRadius: number,
  yPlane: number,
): { x: number; y: number; z: number } {
  const safeTotal = Math.max(1, total);
  const r = maxRadius * Math.sqrt((index + 0.5) / safeTotal);
  const theta = index * 2.399963229728653;
  return {
    x: Math.cos(theta) * r,
    y: yPlane,
    z: Math.sin(theta) * r,
  };
}

function fillParticleColors(
  colorAttr: THREE.BufferAttribute,
  mixWeights: Float32Array,
  starHex: number,
  isDark: boolean,
) {
  const base = new THREE.Color(starHex);
  const highlight = isDark ? new THREE.Color(0xffffff) : base.clone().lerp(new THREE.Color(0xffffff), 0.32);
  const scratch = new THREE.Color();
  const count = mixWeights.length;
  for (let i = 0; i < count; i++) {
    scratch.copy(base).lerp(highlight, mixWeights[i] ?? 0);
    colorAttr.setXYZ(i, scratch.r, scratch.g, scratch.b);
  }
  colorAttr.needsUpdate = true;
}

function computeStarScale(data: GraphNodeData, degree: number): number {
  if (data.kind === "workstream") {
    return Math.min(1.35, 1 + degree * 0.045);
  }
  if (data.kind === "page") {
    return Math.min(1.25, 0.92 + degree * 0.06);
  }
  return Math.min(1.3, 0.85 + Math.log2((data.entries ?? 1) + 1) * 0.08);
}

function buildVisualContext(
  state: {
    readonly selectedId: string | null;
    readonly hoveredId: string | null;
    readonly hoveredClient: string | null;
    readonly searchQuery: string;
    readonly isDark: boolean;
    readonly reducedMotion: boolean;
    readonly adjacency: ReadonlyMap<string, ReadonlySet<string>>;
  },
  starNodes: readonly StarNode[],
): VisualHighlightContext {
  const queryNeedle = state.searchQuery.trim().toLowerCase();
  const clientNeedle = state.hoveredClient?.toLowerCase() ?? null;
  const focusId = state.hoveredId ?? state.selectedId;

  const clientHighlightedIds = new Set<string>();
  if (clientNeedle) {
    for (const n of starNodes) {
      if (n.data.kind === "raw" && n.data.client?.toLowerCase() === clientNeedle) {
        clientHighlightedIds.add(n.id);
        const neighbors = state.adjacency.get(n.id);
        if (neighbors) {
          for (const nb of neighbors) {
            clientHighlightedIds.add(nb);
          }
        }
      }
    }
  }

  const hasClientSpotlight = clientNeedle !== null && clientHighlightedIds.size > 0;
  const anySpotlight = Boolean(queryNeedle || hasClientSpotlight || focusId);

  return {
    isDark: state.isDark,
    reducedMotion: state.reducedMotion,
    selectedId: state.selectedId,
    hoveredId: state.hoveredId,
    focusId,
    queryNeedle,
    hasClientSpotlight,
    clientHighlightedIds,
    anySpotlight,
    adjacency: state.adjacency,
  };
}

function applyClusterStyle(bundle: StarClusterBundle, ctx: VisualHighlightContext) {
  const { node, group, pointsGeo, pointsMat, particleMix, flareMat, coreMat, basePointSize } = bundle;
  const isWs = node.data.kind === "workstream";
  const isActiveWs = isWs && node.data.status === "active";
  const isRaw = node.data.kind === "raw";

  let highlighted = false;
  let dimmed = false;

  if (ctx.queryNeedle) {
    const matched =
      node.data.title.toLowerCase().includes(ctx.queryNeedle) ||
      node.data.slug.toLowerCase().includes(ctx.queryNeedle) ||
      node.data.summary.toLowerCase().includes(ctx.queryNeedle) ||
      (node.data.client?.toLowerCase().includes(ctx.queryNeedle) ?? false);
    highlighted = matched;
    dimmed = !matched;
  } else if (ctx.hasClientSpotlight) {
    highlighted = ctx.clientHighlightedIds.has(node.id);
    dimmed = !highlighted;
  } else if (ctx.focusId) {
    const isSelf = node.id === ctx.focusId;
    const isNeighbor = ctx.adjacency.get(ctx.focusId)?.has(node.id) ?? false;
    highlighted = isSelf || isNeighbor;
    dimmed = !highlighted;
  }

  const isPrimaryFocus = node.id === ctx.selectedId || node.id === ctx.hoveredId;
  const scaleMult = isPrimaryFocus ? (isRaw ? 1.95 : 1.38) : highlighted ? (isRaw ? 1.55 : 1.18) : dimmed ? 0.8 : 1;
  group.scale.setScalar(scaleMult * node.starScale);

  // Recompute particle vertex colors and blending only when the light/dark theme actually flips.
  if (bundle.appliedDark !== ctx.isDark) {
    bundle.appliedDark = ctx.isDark;
    const starHex = starHexFor(node.colorIndex, ctx.isDark);
    const blending = ctx.isDark ? THREE.AdditiveBlending : THREE.NormalBlending;
    const colorAttr = pointsGeo.getAttribute("color") as THREE.BufferAttribute | undefined;
    if (colorAttr) {
      fillParticleColors(colorAttr, particleMix, starHex, ctx.isDark);
    }
    pointsMat.blending = blending;
    pointsMat.needsUpdate = true;
    flareMat.color.setHex(starHex);
    flareMat.blending = blending;
    coreMat.color.setHex(ctx.isDark ? 0xffffff : starHex);
    coreMat.blending = blending;
  }

  const basePointsOpacity = isRaw ? 0.82 : isWs && !isActiveWs ? 0.68 : 0.96;
  pointsMat.opacity = dimmed ? 0.1 : highlighted ? 1 : basePointsOpacity;
  pointsMat.size = isPrimaryFocus ? basePointSize * 1.24 : basePointSize;

  const baseFlareOpacity = ctx.isDark
    ? isActiveWs
      ? 0.92
      : isRaw
        ? 0.54
        : 0.74
    : isActiveWs
      ? 0.58
      : isRaw
        ? 0.34
        : 0.46;
  bundle.targetFlareOpacity = dimmed ? 0.04 : isPrimaryFocus ? 1 : highlighted ? 0.92 : baseFlareOpacity;
  flareMat.opacity = bundle.targetFlareOpacity;

  coreMat.opacity = dimmed ? 0.12 : isPrimaryFocus ? 1 : 0.95;
}

function applyLineStyle(lb: StarLineBundle, ctx: VisualHighlightContext) {
  const { link, material, uniforms } = lb;

  if (lb.appliedDark !== ctx.isDark) {
    lb.appliedDark = ctx.isDark;
    uniforms.u_colorA.value.setHex(starHexFor(link.sourceColorIndex, ctx.isDark));
    uniforms.u_colorB.value.setHex(starHexFor(link.targetColorIndex, ctx.isDark));
    uniforms.u_isDark.value = ctx.isDark ? 1 : 0;
    material.blending = ctx.isDark ? THREE.AdditiveBlending : THREE.NormalBlending;
  }

  const active = ctx.hasClientSpotlight
    ? ctx.clientHighlightedIds.has(link.sourceId) && ctx.clientHighlightedIds.has(link.targetId)
    : ctx.focusId !== null && (link.sourceId === ctx.focusId || link.targetId === ctx.focusId);

  if (active) {
    uniforms.u_baseWidth.value = 0.68;
    uniforms.u_pulseBoost.value = 1.45;
    uniforms.u_speed.value = 0.72;
    uniforms.u_dutySpan.value = 1.2;
    uniforms.u_pulseActive.value = ctx.reducedMotion ? 0 : 1;
    uniforms.u_opacity.value = ctx.isDark ? 0.62 : 0.56;
  } else if (ctx.anySpotlight) {
    uniforms.u_baseWidth.value = 0.32;
    uniforms.u_pulseBoost.value = 0;
    uniforms.u_pulseActive.value = 0;
    uniforms.u_opacity.value = 0.03;
  } else {
    uniforms.u_baseWidth.value = link.involvesRaw ? 0.32 : 0.44;
    uniforms.u_pulseBoost.value = link.involvesRaw ? 1.2 : 1.65;
    uniforms.u_speed.value = 0.42;
    uniforms.u_dutySpan.value = 3.2;
    uniforms.u_pulseActive.value = ctx.reducedMotion || link.involvesRaw ? 0 : 1;
    uniforms.u_opacity.value = link.involvesRaw ? (ctx.isDark ? 0.12 : 0.1) : ctx.isDark ? 0.34 : 0.26;
  }
}

export const Starfield3DCanvas = forwardRef<Starfield3DHandle, Starfield3DCanvasProps>(function Starfield3DCanvas(
  {
    nodes,
    edges,
    adjacency,
    layoutMode,
    autoRotate,
    selectedId,
    hoveredId,
    hoveredClient,
    searchQuery,
    focusNonce,
    isDark,
    reducedMotion,
    width,
    height,
    onSelect,
    onHover,
  },
  ref,
) {
  const mountRef = useRef<HTMLDivElement>(null);
  const graphRef = useRef<ForceGraph3DInstance | null>(null);
  const bundlesRef = useRef<Map<string, StarClusterBundle>>(new Map());
  const lineBundlesRef = useRef<Map<string, StarLineBundle>>(new Map());
  const nodePoolRef = useRef<Map<string, StarNode>>(new Map());
  const linkPoolRef = useRef<Map<string, StarLink>>(new Map());
  const starNodesRef = useRef<StarNode[]>([]);
  const layoutAnimRafRef = useRef<number | null>(null);
  const zoomAnimRef = useRef<{ rafId: number | null; targetDist: number | null }>({ rafId: null, targetDist: null });
  const sparkleCtlRef = useRef<{ start: () => void; stop: () => void } | null>(null);
  const resolutionRef = useRef<THREE.Vector2>(new THREE.Vector2(Math.max(1, width), Math.max(1, height)));

  const callbacksRef = useRef({ onSelect, onHover });
  const visualStateRef = useRef({
    layoutMode,
    autoRotate,
    selectedId,
    hoveredId,
    hoveredClient,
    searchQuery,
    isDark,
    reducedMotion,
    adjacency,
  });

  useEffect(() => {
    callbacksRef.current = { onSelect, onHover };
  }, [onSelect, onHover]);

  useEffect(() => {
    visualStateRef.current = {
      layoutMode,
      autoRotate,
      selectedId,
      hoveredId,
      hoveredClient,
      searchQuery,
      isDark,
      reducedMotion,
      adjacency,
    };
  }, [layoutMode, autoRotate, selectedId, hoveredId, hoveredClient, searchQuery, isDark, reducedMotion, adjacency]);

  function cancelZoomAnimation() {
    if (zoomAnimRef.current.rafId !== null) {
      cancelAnimationFrame(zoomAnimRef.current.rafId);
      zoomAnimRef.current.rafId = null;
    }
    zoomAnimRef.current.targetDist = null;
  }

  useImperativeHandle(
    ref,
    () => ({
      zoomBy(factor: number) {
        const graph = graphRef.current;
        if (!graph) return;

        // Abort any in-flight fly-to tween from ForceGraph3D while preserving controls.target.
        const camera = graph.camera();
        const controls = graph.controls() as unknown as OrbitControlsLike;
        const currentPos = graph.cameraPosition();
        graph.cameraPosition(currentPos, { x: controls.target.x, y: controls.target.y, z: controls.target.z }, 0);

        const offset = new THREE.Vector3().subVectors(camera.position, controls.target);
        const currentDist = offset.length();
        if (currentDist < 0.001) return;

        const baseDist = zoomAnimRef.current.targetDist ?? currentDist;
        const nextDist = Math.min(640, Math.max(65, baseDist / factor));
        zoomAnimRef.current.targetDist = nextDist;

        if (visualStateRef.current.reducedMotion) {
          offset.normalize().multiplyScalar(nextDist);
          camera.position.copy(controls.target).add(offset);
          controls.update();
          zoomAnimRef.current.targetDist = null;
          return;
        }

        if (zoomAnimRef.current.rafId !== null) {
          cancelAnimationFrame(zoomAnimRef.current.rafId);
        }

        const startDist = currentDist;
        const startAt = performance.now();
        const duration = 220;

        const stepZoom = (now: number) => {
          const rawT = Math.min(1, (now - startAt) / duration);
          const ease = 1 - Math.pow(1 - rawT, 3);
          const goal = zoomAnimRef.current.targetDist ?? nextDist;
          const dist = startDist + (goal - startDist) * ease;

          const liveOffset = new THREE.Vector3().subVectors(camera.position, controls.target);
          if (liveOffset.lengthSq() > 0.0001) {
            liveOffset.normalize().multiplyScalar(dist);
            camera.position.copy(controls.target).add(liveOffset);
          }

          if (rawT < 1) {
            zoomAnimRef.current.rafId = requestAnimationFrame(stepZoom);
          } else {
            zoomAnimRef.current.rafId = null;
            zoomAnimRef.current.targetDist = null;
          }
        };
        zoomAnimRef.current.rafId = requestAnimationFrame(stepZoom);
      },
      resetView() {
        const graph = graphRef.current;
        if (!graph) return;
        cancelZoomAnimation();
        const duration = visualStateRef.current.reducedMotion ? 0 : 580;
        graph.zoomToFit(duration, 62);
      },
      getNodeScreenCoords(id: string) {
        const graph = graphRef.current;
        if (!graph) return null;
        const target = starNodesRef.current.find((n) => n.id === id);
        if (!target || typeof target.x !== "number" || typeof target.y !== "number" || typeof target.z !== "number") {
          return null;
        }
        const projected = new THREE.Vector3(target.x, target.y, target.z).project(graph.camera());
        // Ignore stars behind the camera or beyond the far clip plane so hover pills never mirror onto the screen.
        if (projected.z < -1 || projected.z > 1) {
          return null;
        }
        return {
          x: (projected.x * 0.5 + 0.5) * resolutionRef.current.x,
          y: (-projected.y * 0.5 + 0.5) * resolutionRef.current.y,
        };
      },
    }),
    [],
  );

  // Mount ForceGraph3D once with twinkling particle star clusters and flowing hairline ribbon links.
  useEffect(() => {
    const el = mountRef.current;
    if (!el) return;

    const hitSphere = new THREE.SphereGeometry(1, 8, 8);
    const ribbonGeo = createRibbonGeometry(24);
    const sparkleTex = createSparkleTexture();
    const flareTex = createStarFlareTexture();

    // Prevent three-forcegraph's internal ThreeDigest.onRemoveObj from prematurely disposing component-shared GPU assets.
    const realDispose = {
      hitSphere: hitSphere.dispose.bind(hitSphere),
      ribbonGeo: ribbonGeo.dispose.bind(ribbonGeo),
      sparkleTex: sparkleTex.dispose.bind(sparkleTex),
      flareTex: flareTex.dispose.bind(flareTex),
    };
    const noop = () => {};
    hitSphere.dispose = noop;
    ribbonGeo.dispose = noop;
    sparkleTex.dispose = noop;
    flareTex.dispose = noop;

    const graph = new ForceGraph3D(el, {
      controlType: "orbit",
      rendererConfig: {
        antialias: true,
        alpha: true,
        powerPreference: "high-performance",
      },
    });

    graph
      .backgroundColor("rgba(0,0,0,0)")
      .showNavInfo(false)
      .nodeLabel("")
      .enableNodeDrag(false)
      .linkCurvature(0)
      .linkDirectionalParticles(0)
      .d3AlphaDecay(0.036)
      .d3VelocityDecay(0.35)
      .warmupTicks(45)
      .cooldownTicks(110);

    const renderer = graph.renderer();
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    renderer.setClearColor(0x000000, 0);

    const controls = graph.controls() as unknown as OrbitControlsLike;
    controls.enableDamping = true;
    controls.dampingFactor = 0.08;
    controls.rotateSpeed = 0.72;
    controls.zoomSpeed = 0.9;
    controls.minDistance = 60;
    controls.maxDistance = 680;
    controls.autoRotate = visualStateRef.current.autoRotate && !visualStateRef.current.reducedMotion;
    controls.autoRotateSpeed = 0.4;

    const linkForce = graph.d3Force("link") as unknown as LinkForceLike | undefined;
    linkForce?.distance?.((link) => (link.involvesRaw ? 64 : link.involvesWs ? 76 : 58));
    linkForce?.strength?.((link) => (link.involvesRaw ? 0.34 : 0.56));

    const chargeForce = graph.d3Force("charge") as unknown as ChargeForceLike | undefined;
    chargeForce?.strength?.((node) => (node.data.kind === "workstream" ? -135 : node.data.kind === "page" ? -72 : -22));
    chargeForce?.theta?.(0.92);
    chargeForce?.distanceMax?.(290);

    graph
      .nodeThreeObject((rawNode) => {
        const node = rawNode as StarNode;
        const currentDark = visualStateRef.current.isDark;
        const starHex = starHexFor(node.colorIndex, currentDark);
        const rng = createSeededRng(hashString(node.id));
        const group = new THREE.Group();

        const isWs = node.data.kind === "workstream";
        const isActiveWs = isWs && node.data.status === "active";
        const isPage = node.data.kind === "page";
        const isRaw = node.data.kind === "raw";

        const coreParticles = isActiveWs ? 36 : isWs ? 20 : isPage ? (node.degree >= 2 ? 22 : 14) : 5;
        const ringParticles = isActiveWs ? 18 : 0;
        const totalParticles = coreParticles + ringParticles;
        const cloudRadius = isActiveWs ? 6.8 : isWs ? 5.0 : isPage ? (node.isOrphan ? 2.7 : 4.0) : 1.8;

        const positions = new Float32Array(totalParticles * 3);
        const colors = new Float32Array(totalParticles * 3);
        const particleMix = new Float32Array(totalParticles);

        for (let i = 0; i < coreParticles; i++) {
          const u = rng();
          const v = rng();
          const theta = u * Math.PI * 2;
          const phi = Math.acos(2 * v - 1);
          const dist = Math.pow(rng(), 1.65) * cloudRadius;
          positions[i * 3] = dist * Math.sin(phi) * Math.cos(theta);
          positions[i * 3 + 1] = dist * Math.cos(phi);
          positions[i * 3 + 2] = dist * Math.sin(phi) * Math.sin(theta);
          particleMix[i] = dist < cloudRadius * 0.35 ? 0.55 + rng() * 0.45 : rng() * 0.35;
        }

        const tilt = (rng() - 0.5) * 0.9 + 0.55;
        const cosT = Math.cos(tilt);
        const sinT = Math.sin(tilt);
        for (let j = 0; j < ringParticles; j++) {
          const idx = coreParticles + j;
          const angle = (j / ringParticles) * Math.PI * 2 + rng() * 0.25;
          const ringR = cloudRadius * (1.28 + rng() * 0.24);
          const rx = Math.cos(angle) * ringR;
          const rz = Math.sin(angle) * ringR;
          positions[idx * 3] = rx;
          positions[idx * 3 + 1] = rz * sinT;
          positions[idx * 3 + 2] = rz * cosT;
          particleMix[idx] = 0.25 + rng() * 0.45;
        }

        const pointsGeo = new THREE.BufferGeometry();
        pointsGeo.setAttribute("position", new THREE.BufferAttribute(positions, 3));
        const colorAttr = new THREE.BufferAttribute(colors, 3);
        fillParticleColors(colorAttr, particleMix, starHex, currentDark);
        pointsGeo.setAttribute("color", colorAttr);

        const basePointSize = isActiveWs ? 2.65 : isWs ? 2.1 : isPage ? 2.0 : 1.5;
        const pointsMat = new THREE.PointsMaterial({
          size: basePointSize,
          map: sparkleTex,
          vertexColors: true,
          transparent: true,
          opacity: isRaw ? 0.82 : isWs && !isActiveWs ? 0.68 : 0.95,
          depthWrite: false,
          sizeAttenuation: true,
          blending: currentDark ? THREE.AdditiveBlending : THREE.NormalBlending,
        });
        const points = new THREE.Points(pointsGeo, pointsMat);
        group.add(points);

        const baseFlareSize = isActiveWs ? 19.5 : isWs ? 12.5 : isPage ? (node.isOrphan ? 7.2 : 11.0) : 5.2;
        const flareMat = new THREE.SpriteMaterial({
          map: flareTex,
          color: starHex,
          transparent: true,
          opacity: currentDark ? (isActiveWs ? 0.9 : isPage ? 0.72 : 0.52) : isActiveWs ? 0.56 : isPage ? 0.46 : 0.34,
          depthWrite: false,
          blending: currentDark ? THREE.AdditiveBlending : THREE.NormalBlending,
        });
        const flareSprite = new THREE.Sprite(flareMat);
        flareSprite.scale.set(baseFlareSize, baseFlareSize, 1);
        group.add(flareSprite);

        const baseCoreSize = isActiveWs ? 5.8 : isWs ? 4.3 : isPage ? (node.isOrphan ? 2.9 : 4.0) : 2.2;
        const coreMat = new THREE.SpriteMaterial({
          map: sparkleTex,
          color: currentDark ? 0xffffff : starHex,
          transparent: true,
          opacity: isRaw ? 0.85 : 0.98,
          depthWrite: false,
          blending: currentDark ? THREE.AdditiveBlending : THREE.NormalBlending,
        });
        const coreSprite = new THREE.Sprite(coreMat);
        coreSprite.scale.set(baseCoreSize, baseCoreSize, 1);
        group.add(coreSprite);

        const hitMat = new THREE.MeshBasicMaterial({
          transparent: true,
          opacity: 0,
          depthWrite: false,
        });
        const hitMesh = new THREE.Mesh(hitSphere, hitMat);
        hitMesh.scale.setScalar(Math.max(4.5, cloudRadius * 1.12));
        group.add(hitMesh);

        const bundle: StarClusterBundle = {
          node,
          group,
          points,
          pointsGeo,
          pointsMat,
          particleMix,
          flareSprite,
          flareMat,
          coreMat,
          baseFlareSize,
          basePointSize,
          phase: rng() * Math.PI * 2,
          spinSpeed: (isActiveWs ? 0.32 : isPage ? 0.24 : 0.16) * (rng() > 0.5 ? 1 : -1),
          appliedDark: currentDark,
          targetFlareOpacity: flareMat.opacity,
        };

        // Immediately sync visual state against latest spotlight/search/selection so async kapsule digest never flashes defaults.
        const ctx = buildVisualContext(visualStateRef.current, starNodesRef.current);
        applyClusterStyle(bundle, ctx);

        bundlesRef.current.set(node.id, bundle);
        return group;
      })
      .linkThreeObject((rawLink) => {
        const link = rawLink as StarLink;
        const currentDark = visualStateRef.current.isDark;
        const uniforms: StarRibbonUniforms = {
          u_start: { value: new THREE.Vector3() },
          u_end: { value: new THREE.Vector3() },
          u_resolution: { value: resolutionRef.current },
          u_time: { value: performance.now() * 0.001 },
          u_phase: { value: link.phase },
          u_speed: { value: 0.42 },
          u_dutySpan: { value: 3.2 },
          u_baseWidth: { value: link.involvesRaw ? 0.32 : 0.44 },
          u_pulseBoost: { value: link.involvesRaw ? 1.2 : 1.65 },
          u_pulseActive: { value: 0 },
          u_colorA: { value: new THREE.Color(starHexFor(link.sourceColorIndex, currentDark)) },
          u_colorB: { value: new THREE.Color(starHexFor(link.targetColorIndex, currentDark)) },
          u_opacity: { value: 0.26 },
          u_isDark: { value: currentDark ? 1 : 0 },
        };

        const material = new THREE.ShaderMaterial({
          vertexShader: RIBBON_VERTEX_SHADER,
          fragmentShader: RIBBON_FRAGMENT_SHADER,
          uniforms: uniforms as unknown as Record<string, THREE.IUniform>,
          transparent: true,
          depthWrite: false,
          side: THREE.DoubleSide,
          blending: currentDark ? THREE.AdditiveBlending : THREE.NormalBlending,
        });

        const mesh = new THREE.Mesh(ribbonGeo, material);
        mesh.frustumCulled = false;

        const bundle: StarLineBundle = { link, material, uniforms, appliedDark: currentDark };
        const ctx = buildVisualContext(visualStateRef.current, starNodesRef.current);
        applyLineStyle(bundle, ctx);

        lineBundlesRef.current.set(link.id, bundle);
        return mesh;
      })
      .linkPositionUpdate((obj, { start, end }, rawLink) => {
        const link = rawLink as StarLink;
        const bundle = lineBundlesRef.current.get(link.id);
        if (bundle) {
          bundle.uniforms.u_start.value.set(start.x, start.y, start.z);
          bundle.uniforms.u_end.value.set(end.x, end.y, end.z);
        } else if (obj instanceof THREE.Mesh && obj.material instanceof THREE.ShaderMaterial) {
          const startU = obj.material.uniforms.u_start as { value: THREE.Vector3 } | undefined;
          const endU = obj.material.uniforms.u_end as { value: THREE.Vector3 } | undefined;
          startU?.value.set(start.x, start.y, start.z);
          endU?.value.set(end.x, end.y, end.z);
        }
        return true;
      })
      .onNodeHover((rawNode) => {
        const node = rawNode as StarNode | null;
        callbacksRef.current.onHover(node ? node.id : null);
      })
      .onNodeClick((rawNode) => {
        const node = rawNode as StarNode;
        callbacksRef.current.onSelect(node.id);
      })
      .onBackgroundClick(() => {
        callbacksRef.current.onSelect(null);
      });

    graph.cameraPosition({ x: 0, y: 36, z: 320 });
    graphRef.current = graph;

    const bundles = bundlesRef.current;
    const lineBundles = lineBundlesRef.current;
    const nodePool = nodePoolRef.current;
    const linkPool = linkPoolRef.current;
    const zoomAnim = zoomAnimRef.current;

    let sparkleRafId: number | null = null;
    let lastTick = performance.now();

    const stopSparkle = () => {
      if (sparkleRafId !== null) {
        cancelAnimationFrame(sparkleRafId);
        sparkleRafId = null;
      }
    };

    const tickSparkle = (now: number) => {
      sparkleRafId = null;
      if (document.hidden || visualStateRef.current.reducedMotion) return;
      const dt = Math.min(0.05, Math.max(0.001, (now - lastTick) / 1000));
      lastTick = now;

      const t = now * 0.001;
      for (const b of bundles.values()) {
        b.points.rotation.y += dt * b.spinSpeed;
        b.points.rotation.x += dt * b.spinSpeed * 0.38;
        const twinkle = 0.88 + 0.14 * Math.sin(t * 2.1 + b.phase);
        b.flareMat.opacity = Math.min(1, b.targetFlareOpacity * twinkle);
        const flareScale = b.baseFlareSize * (0.94 + 0.08 * Math.sin(t * 1.7 + b.phase));
        b.flareSprite.scale.set(flareScale, flareScale, 1);
      }
      for (const lb of lineBundles.values()) {
        lb.uniforms.u_time.value = t;
      }
      sparkleRafId = requestAnimationFrame(tickSparkle);
    };

    const startSparkle = () => {
      if (document.hidden || visualStateRef.current.reducedMotion || sparkleRafId !== null) return;
      lastTick = performance.now();
      sparkleRafId = requestAnimationFrame(tickSparkle);
    };

    sparkleCtlRef.current = { start: startSparkle, stop: stopSparkle };
    startSparkle();

    const onVisibility = () => {
      if (document.hidden) {
        graph.pauseAnimation();
        stopSparkle();
      } else {
        graph.resumeAnimation();
        startSparkle();
      }
    };
    document.addEventListener("visibilitychange", onVisibility);

    return () => {
      document.removeEventListener("visibilitychange", onVisibility);
      sparkleCtlRef.current = null;
      stopSparkle();
      if (layoutAnimRafRef.current !== null) cancelAnimationFrame(layoutAnimRafRef.current);
      if (zoomAnim.rafId !== null) cancelAnimationFrame(zoomAnim.rafId);
      bundles.clear();
      lineBundles.clear();
      nodePool.clear();
      linkPool.clear();
      graph._destructor();
      realDispose.hitSphere();
      realDispose.ribbonGeo();
      realDispose.sparkleTex();
      realDispose.flareTex();
      graphRef.current = null;
    };
  }, []);

  // Stop or restart the sparkle rAF loop whenever reducedMotion toggles.
  useEffect(() => {
    if (reducedMotion) {
      sparkleCtlRef.current?.stop();
    } else {
      sparkleCtlRef.current?.start();
    }
  }, [reducedMotion]);

  // Resize renderer and ribbon resolution uniform smoothly when viewport changes.
  useEffect(() => {
    const graph = graphRef.current;
    if (!graph || width <= 0 || height <= 0) return;
    resolutionRef.current.set(width, height);
    graph.width(width).height(height);
  }, [width, height]);

  // Sync graph dataset while preserving object references for unchanged stars/links to prevent needless rebuilds.
  useEffect(() => {
    const graph = graphRef.current;
    if (!graph) return;

    const wsList = nodes.filter((n) => n.kind === "workstream");
    const pageList = nodes.filter((n) => n.kind === "page");
    const rawList = nodes.filter((n) => n.kind === "raw");

    const wsIndex = new Map(wsList.map((n, i) => [n.id, i]));
    const pageIndex = new Map(pageList.map((n, i) => [n.id, i]));
    const rawIndex = new Map(rawList.map((n, i) => [n.id, i]));

    const visibleNodeIds = new Set<string>();
    const starNodes: StarNode[] = nodes.map((data) => {
      visibleNodeIds.add(data.id);
      const degree = adjacency.get(data.id)?.size ?? 0;
      const isOrphan = data.kind === "page" && degree === 0;
      const starScale = computeStarScale(data, degree);

      const existing = nodePoolRef.current.get(data.id);
      if (existing) {
        existing.data = data;
        existing.degree = degree;
        existing.isOrphan = isOrphan;
        existing.starScale = starScale;
        return existing;
      }

      const colorIndex = hashString(data.id) % DARK_STAR_COLORS.length;
      let seed: { x: number; y: number; z: number };
      if (data.kind === "workstream") {
        seed = fibonacciSpherePoint(wsIndex.get(data.id) ?? 0, wsList.length, 62);
      } else if (data.kind === "page") {
        seed = fibonacciSpherePoint(pageIndex.get(data.id) ?? 0, pageList.length, isOrphan ? 162 : 112);
      } else {
        const idx = rawIndex.get(data.id) ?? 0;
        const shellR = degree > 0 ? 132 : 176 + (idx % 5) * 14;
        seed = fibonacciSpherePoint(idx, rawList.length, shellR);
      }

      const created: StarNode = {
        id: data.id,
        colorIndex,
        data,
        degree,
        isOrphan,
        starScale,
        x: seed.x,
        y: seed.y,
        z: seed.z,
      };
      nodePoolRef.current.set(data.id, created);
      return created;
    });

    // Drop stale entries from bundles map for nodes that are no longer in the visible set.
    for (const id of bundlesRef.current.keys()) {
      if (!visibleNodeIds.has(id)) {
        bundlesRef.current.delete(id);
      }
    }

    const nodeById = new Map(starNodes.map((n) => [n.id, n]));
    const visibleLinkIds = new Set<string>();
    const starLinks: StarLink[] = [];
    for (const e of edges) {
      const s = nodeById.get(e.source);
      const t = nodeById.get(e.target);
      if (!s || !t) continue;
      const id = `${e.source}->${e.target}`;
      visibleLinkIds.add(id);
      const existing = linkPoolRef.current.get(id);
      if (existing) {
        existing.source = s;
        existing.target = t;
        starLinks.push(existing);
        continue;
      }
      const created: StarLink = {
        id,
        sourceId: s.id,
        targetId: t.id,
        sourceColorIndex: s.colorIndex,
        targetColorIndex: t.colorIndex,
        phase: (hashString(id) % 1000) / 1000,
        source: s,
        target: t,
        involvesRaw: s.data.kind === "raw" || t.data.kind === "raw",
        involvesWs: s.data.kind === "workstream" || t.data.kind === "workstream",
      };
      linkPoolRef.current.set(id, created);
      starLinks.push(created);
    }

    for (const id of lineBundlesRef.current.keys()) {
      if (!visibleLinkIds.has(id)) {
        lineBundlesRef.current.delete(id);
      }
    }

    starNodesRef.current = starNodes;
    graph.graphData({ nodes: starNodes, links: starLinks });
  }, [nodes, edges, adjacency]);

  // Morph smoothly between 3D spatial layouts: constellation / sphere / layered.
  useEffect(() => {
    const graph = graphRef.current;
    const allNodes = starNodesRef.current;
    if (!graph || allNodes.length === 0) return;

    if (layoutAnimRafRef.current !== null) {
      cancelAnimationFrame(layoutAnimRafRef.current);
      layoutAnimRafRef.current = null;
    }

    if (layoutMode === "constellation") {
      for (const n of allNodes) {
        n.fx = undefined;
        n.fy = undefined;
        n.fz = undefined;
      }
      graph.d3ReheatSimulation();
      return;
    }

    const targets = new Map<string, { x: number; y: number; z: number }>();
    if (layoutMode === "sphere") {
      const radius = Math.max(125, Math.min(205, 110 + Math.sqrt(allNodes.length) * 8.5));
      allNodes.forEach((n, idx) => {
        targets.set(n.id, fibonacciSpherePoint(idx, allNodes.length, radius));
      });
    } else {
      const wsNodes = allNodes.filter((n) => n.data.kind === "workstream");
      const pageNodes = allNodes.filter((n) => n.data.kind === "page");
      const rawNodes = allNodes.filter((n) => n.data.kind === "raw");
      wsNodes.forEach((n, idx) => targets.set(n.id, phyllotaxisDiskPoint(idx, wsNodes.length, 85, 88)));
      pageNodes.forEach((n, idx) => targets.set(n.id, phyllotaxisDiskPoint(idx, pageNodes.length, 138, 0)));
      rawNodes.forEach((n, idx) => targets.set(n.id, phyllotaxisDiskPoint(idx, rawNodes.length, 185, -90)));
    }

    if (reducedMotion) {
      for (const n of allNodes) {
        const dst = targets.get(n.id);
        if (!dst) continue;
        n.x = dst.x;
        n.y = dst.y;
        n.z = dst.z;
        n.fx = dst.x;
        n.fy = dst.y;
        n.fz = dst.z;
      }
      graph.d3ReheatSimulation();
      return;
    }

    const starts = new Map(allNodes.map((n) => [n.id, { x: n.x ?? 0, y: n.y ?? 0, z: n.z ?? 0 }]));
    const startAt = performance.now();
    const duration = 640;

    const animateMorph = (now: number) => {
      const rawT = Math.min(1, (now - startAt) / duration);
      const ease = 1 - Math.pow(1 - rawT, 3);
      for (const n of allNodes) {
        const src = starts.get(n.id);
        const dst = targets.get(n.id);
        if (!src || !dst) continue;
        const nx = src.x + (dst.x - src.x) * ease;
        const ny = src.y + (dst.y - src.y) * ease;
        const nz = src.z + (dst.z - src.z) * ease;
        n.x = nx;
        n.y = ny;
        n.z = nz;
        n.fx = nx;
        n.fy = ny;
        n.fz = nz;
      }
      graph.d3ReheatSimulation();
      if (rawT < 1) {
        layoutAnimRafRef.current = requestAnimationFrame(animateMorph);
      } else {
        layoutAnimRafRef.current = null;
      }
    };
    layoutAnimRafRef.current = requestAnimationFrame(animateMorph);

    return () => {
      if (layoutAnimRafRef.current !== null) {
        cancelAnimationFrame(layoutAnimRafRef.current);
        layoutAnimRafRef.current = null;
      }
    };
  }, [layoutMode, nodes, edges, reducedMotion]);

  // Synchronize spotlight, hover, search, theme, and auto-rotate across existing 3D objects.
  useEffect(() => {
    const graph = graphRef.current;
    if (!graph) return;

    const ctx = buildVisualContext(
      { selectedId, hoveredId, hoveredClient, searchQuery, isDark, reducedMotion, adjacency },
      starNodesRef.current,
    );

    const controls = graph.controls() as unknown as OrbitControlsLike;
    controls.autoRotate =
      autoRotate && !reducedMotion && !ctx.focusId && !ctx.hasClientSpotlight && ctx.queryNeedle.length === 0;

    for (const bundle of bundlesRef.current.values()) {
      applyClusterStyle(bundle, ctx);
    }

    for (const lb of lineBundlesRef.current.values()) {
      applyLineStyle(lb, ctx);
    }
  }, [nodes, edges, adjacency, autoRotate, selectedId, hoveredId, hoveredClient, searchQuery, isDark, reducedMotion]);

  // Smooth 3D fly-to camera focus when selecting a star or clicking a workstream in the side panel.
  useEffect(() => {
    if (!selectedId || focusNonce === 0) return;
    const graph = graphRef.current;
    if (!graph) return;
    const target = starNodesRef.current.find((n) => n.id === selectedId);
    if (!target || typeof target.x !== "number" || typeof target.y !== "number" || typeof target.z !== "number") {
      return;
    }
    cancelZoomAnimation();
    const distance = target.data.kind === "raw" ? 94 : target.data.kind === "workstream" ? 130 : 112;
    const len = Math.hypot(target.x, target.y, target.z);
    const dirX = len > 0.01 ? target.x / len : 0;
    const dirY = len > 0.01 ? target.y / len : 0.25;
    const dirZ = len > 0.01 ? target.z / len : 1;

    graph.cameraPosition(
      {
        x: target.x + dirX * distance,
        y: target.y + dirY * distance + 14,
        z: target.z + dirZ * distance,
      },
      { x: target.x, y: target.y, z: target.z },
      reducedMotion ? 0 : 720,
    );
  }, [selectedId, focusNonce, reducedMotion]);

  // Gently orient camera toward the centroid of highlighted client stars when hovering a client capsule.
  useEffect(() => {
    if (!hoveredClient || selectedId) return;
    const graph = graphRef.current;
    if (!graph) return;
    const needle = hoveredClient.toLowerCase();
    const matches = starNodesRef.current.filter(
      (n) =>
        n.data.kind === "raw" &&
        n.data.client?.toLowerCase() === needle &&
        typeof n.x === "number" &&
        typeof n.y === "number" &&
        typeof n.z === "number",
    );
    if (matches.length === 0) return;

    let sx = 0;
    let sy = 0;
    let sz = 0;
    for (const m of matches) {
      sx += m.x ?? 0;
      sy += m.y ?? 0;
      sz += m.z ?? 0;
    }
    const cx = sx / matches.length;
    const cy = sy / matches.length;
    const cz = sz / matches.length;
    const len = Math.hypot(cx, cy, cz);
    if (len < 1) return;

    cancelZoomAnimation();
    const currentCam = graph.cameraPosition();
    const currentDist = Math.max(240, Math.min(400, Math.hypot(currentCam.x, currentCam.y, currentCam.z)));
    graph.cameraPosition(
      {
        x: (cx / len) * currentDist,
        y: (cy / len) * currentDist + 24,
        z: (cz / len) * currentDist,
      },
      { x: 0, y: 0, z: 0 },
      reducedMotion ? 0 : 650,
    );
  }, [hoveredClient, selectedId, reducedMotion]);

  return <div ref={mountRef} className="relative z-[1] size-full cursor-grab active:cursor-grabbing" />;
});
