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
  readonly phase: number;
  readonly spinSpeed: number;
  data: GraphNodeData;
  degree: number;
  isOrphan: boolean;
  starScale: number;
  appliedScale: number;
  hitRadius: number;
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
  readonly phase: number;
  readonly involvesRaw: boolean;
  readonly involvesWs: boolean;
  source: string | StarNode;
  target: string | StarNode;
}

interface VisualHighlightContext {
  readonly isDark: boolean;
  readonly ambientMotion: boolean;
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
  addEventListener?: (type: string, listener: () => void) => void;
  removeEventListener?: (type: string, listener: () => void) => void;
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

interface BatchedGpuScene {
  readonly root: THREE.Group;
  readonly nodeTex: THREE.DataTexture;
  readonly nodeTexData: Float32Array;
  readonly nodeCount: number;
  readonly links: readonly StarLink[];
  readonly pointsMat: THREE.ShaderMaterial;
  readonly flareMat: THREE.ShaderMaterial;
  readonly coreMat: THREE.ShaderMaterial;
  readonly ribbonMat: THREE.ShaderMaterial | null;
  readonly linkMetaAttr: THREE.InstancedBufferAttribute | null;
  readonly linkStyleAttr: THREE.InstancedBufferAttribute | null;
  dispose: () => void;
}

export interface Starfield3DHandle {
  zoomBy: (factor: number) => void;
  resetView: () => void;
  getNodeScreenCoords: (id: string) => { x: number; y: number } | null;
}

interface Starfield3DCanvasProps {
  readonly active?: boolean;
  readonly ambientMotion?: boolean;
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

const NODE_TEX_ROWS = 3;
const ROW0_V = 0.5 / NODE_TEX_ROWS;
const ROW1_V = 1.5 / NODE_TEX_ROWS;
const ROW2_V = 2.5 / NODE_TEX_ROWS;

const POINTS_VERTEX_SHADER = `
uniform sampler2D u_nodeTex;
uniform float u_nodeCount;
uniform float u_time;
uniform float u_pointScale;
uniform float u_reducedMotion;
uniform float u_isDark;

attribute vec4 a_meta; // x: nodeIndex, y: mixWeight, z: spinSpeed, w: baseSize

varying vec3 v_color;
varying float v_alpha;

void main() {
  float u = (a_meta.x + 0.5) / u_nodeCount;
  vec4 row0 = texture2D(u_nodeTex, vec2(u, ${ROW0_V.toFixed(7)}));
  vec4 row1 = texture2D(u_nodeTex, vec2(u, ${ROW1_V.toFixed(7)}));
  vec4 row2 = texture2D(u_nodeTex, vec2(u, ${ROW2_V.toFixed(7)}));

  float angleY = (1.0 - u_reducedMotion) * u_time * a_meta.z;
  float angleX = angleY * 0.38;
  float cy = cos(angleY);
  float sy = sin(angleY);
  float cx = cos(angleX);
  float sx = sin(angleX);

  vec3 p = position;
  vec3 px = vec3(p.x, p.y * cx - p.z * sx, p.y * sx + p.z * cx);
  vec3 rotated = vec3(px.x * cy + px.z * sy, px.y, -px.x * sy + px.z * cy);

  vec3 worldPos = row0.xyz + rotated * row0.w;
  vec4 mvPos = modelViewMatrix * vec4(worldPos, 1.0);
  gl_Position = projectionMatrix * mvPos;

  float size = a_meta.w * row2.z;
  gl_PointSize = clamp(size * (u_pointScale / max(-mvPos.z, 1.0)), 1.0, 96.0);

  vec3 baseCol = row1.rgb;
  vec3 highlight = mix(mix(baseCol, vec3(1.0), 0.32), vec3(1.0), u_isDark);
  v_color = mix(baseCol, highlight, a_meta.y);
  v_alpha = row1.a;
}
`;

const POINTS_FRAGMENT_SHADER = `
uniform sampler2D u_map;
varying vec3 v_color;
varying float v_alpha;

void main() {
  vec4 tex = texture2D(u_map, gl_PointCoord);
  float alpha = tex.a * v_alpha;
  if (alpha < 0.004) discard;
  gl_FragColor = vec4(v_color * tex.rgb, alpha);
  #include <colorspace_fragment>
}
`;

const BILLBOARD_VERTEX_SHADER = `
uniform sampler2D u_nodeTex;
uniform float u_nodeCount;
uniform float u_time;
uniform float u_reducedMotion;
uniform float u_isDark;
uniform float u_isCore;

attribute vec2 a_star; // x: nodeIndex, y: baseSize

varying vec2 v_uv;
varying vec3 v_color;
varying float v_alpha;

void main() {
  float u = (a_star.x + 0.5) / u_nodeCount;
  vec4 row0 = texture2D(u_nodeTex, vec2(u, ${ROW0_V.toFixed(7)}));
  vec4 row1 = texture2D(u_nodeTex, vec2(u, ${ROW1_V.toFixed(7)}));
  vec4 row2 = texture2D(u_nodeTex, vec2(u, ${ROW2_V.toFixed(7)}));

  float anim = 1.0 - u_reducedMotion;
  float phase = row2.w;
  float flareBreath = mix(1.0, 0.94 + 0.08 * sin(u_time * 1.7 + phase), anim);
  float flareTwinkle = mix(1.0, 0.88 + 0.14 * sin(u_time * 2.1 + phase), anim);

  float worldSize = a_star.y * row0.w * mix(flareBreath, 1.0, u_isCore);

  vec4 mvCenter = modelViewMatrix * vec4(row0.xyz, 1.0);
  mvCenter.xy += position.xy * worldSize;
  gl_Position = projectionMatrix * mvCenter;

  v_uv = uv;
  vec3 starCol = row1.rgb;
  v_color = mix(starCol, mix(starCol, vec3(1.0), u_isDark), u_isCore);
  v_alpha = mix(min(1.0, row2.x * flareTwinkle), row2.y, u_isCore);
}
`;

const BILLBOARD_FRAGMENT_SHADER = `
uniform sampler2D u_map;
varying vec2 v_uv;
varying vec3 v_color;
varying float v_alpha;

void main() {
  vec4 tex = texture2D(u_map, v_uv);
  float alpha = tex.a * v_alpha;
  if (alpha < 0.004) discard;
  gl_FragColor = vec4(v_color * tex.rgb, alpha);
  #include <colorspace_fragment>
}
`;

const RIBBON_VERTEX_SHADER = `
uniform sampler2D u_nodeTex;
uniform float u_nodeCount;
uniform vec2 u_resolution;
uniform float u_time;

attribute float a_t;
attribute float a_side;
attribute vec2 a_endpoints; // x: sourceIndex, y: targetIndex
attribute vec4 a_linkMeta;  // x: phase, y: speed, z: dutySpan, w: pulseActive
attribute vec4 a_linkStyle; // x: baseWidth, y: pulseBoost, z: opacity

varying float v_t;
varying float v_side;
varying float v_pulse;
varying float v_depthFade;
varying vec3 v_colorA;
varying vec3 v_colorB;
varying float v_opacity;

void main() {
  float uA = (a_endpoints.x + 0.5) / u_nodeCount;
  float uB = (a_endpoints.y + 0.5) / u_nodeCount;
  vec3 startPos = texture2D(u_nodeTex, vec2(uA, ${ROW0_V.toFixed(7)})).xyz;
  vec3 endPos = texture2D(u_nodeTex, vec2(uB, ${ROW0_V.toFixed(7)})).xyz;

  vec4 clipA = projectionMatrix * modelViewMatrix * vec4(startPos, 1.0);
  vec4 clipB = projectionMatrix * modelViewMatrix * vec4(endPos, 1.0);

  // Clip segment against near plane in clip space so links crossing behind the camera never invert tangents
  const float NEAR_W = 0.05;
  if (clipA.w < NEAR_W && clipB.w < NEAR_W) {
    gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
    v_t = a_t;
    v_side = a_side;
    v_pulse = 0.0;
    v_depthFade = 0.0;
    v_colorA = vec3(0.0);
    v_colorB = vec3(0.0);
    v_opacity = 0.0;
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

  float pulse = 0.0;
  if (a_linkMeta.w > 0.001) {
    float span = max(a_linkMeta.z, 1.05);
    float head = mod(u_time * a_linkMeta.y + a_linkMeta.x * span, span);
    float delta = head - a_t;
    float wave = 0.0;
    if (delta >= 0.0 && delta < 0.44) {
      wave = exp(-delta * 10.5);
    } else if (delta < 0.0 && delta > -0.045) {
      wave = smoothstep(-0.045, 0.0, delta);
    }
    float endTaper = smoothstep(0.0, 0.055, a_t) * smoothstep(1.0, 0.945, a_t);
    pulse = wave * endTaper * a_linkMeta.w;
  }

  float depthFade = clamp(1.16 - smoothstep(210.0, 560.0, clipPos.w) * 0.72, 0.26, 1.0);
  float pxHalfWidth = a_linkStyle.x * (0.82 + 0.18 * depthFade) * (1.0 + pulse * a_linkStyle.y);
  vec2 offsetNdc = normal * a_side * (pxHalfWidth * 2.0 / max(u_resolution, vec2(1.0)));
  clipPos.xy += offsetNdc * clipPos.w;

  gl_Position = clipPos;
  v_t = a_t;
  v_side = a_side;
  v_pulse = pulse;
  v_depthFade = depthFade;
  v_colorA = texture2D(u_nodeTex, vec2(uA, ${ROW1_V.toFixed(7)})).rgb;
  v_colorB = texture2D(u_nodeTex, vec2(uB, ${ROW1_V.toFixed(7)})).rgb;
  v_opacity = a_linkStyle.z;
}
`;

const RIBBON_FRAGMENT_SHADER = `
uniform float u_isDark;

varying float v_t;
varying float v_side;
varying float v_pulse;
varying float v_depthFade;
varying vec3 v_colorA;
varying vec3 v_colorB;
varying float v_opacity;

void main() {
  float dist = abs(v_side);
  float coreMask = exp(-dist * dist * 3.4);
  float edgeFade = 1.0 - smoothstep(0.32, 1.0, dist);
  float profile = mix(edgeFade, coreMask, 0.52);

  vec3 gradCol = mix(v_colorA, v_colorB, v_t);
  vec3 highlight = mix(gradCol * 1.12 + vec3(0.24), vec3(1.0), u_isDark * 0.8 + 0.14);
  vec3 col = mix(gradCol, highlight, clamp(v_pulse * 0.92, 0.0, 1.0));

  float alpha = (v_opacity + v_pulse * (1.0 - v_opacity) * 0.86) * profile * v_depthFade;
  if (alpha < 0.004) discard;
  gl_FragColor = vec4(col, alpha);
  #include <colorspace_fragment>
}
`;

function createRibbonBaseGeometry(segments = 20): THREE.BufferGeometry {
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

function computeStarScale(data: GraphNodeData, degree: number): number {
  if (data.kind === "workstream") {
    return Math.min(1.35, 1 + degree * 0.045);
  }
  if (data.kind === "page") {
    return Math.min(1.25, 0.92 + degree * 0.06);
  }
  return Math.min(1.3, 0.85 + Math.log2((data.entries ?? 1) + 1) * 0.08);
}

function computeCloudRadius(data: GraphNodeData, isOrphan: boolean): number {
  if (data.kind === "workstream") {
    return data.status === "active" ? 6.8 : 5.0;
  }
  if (data.kind === "page") {
    return isOrphan ? 2.7 : 4.0;
  }
  return 1.8;
}

function computePointScale(height: number, dpr: number, camera: THREE.Camera): number {
  const fovDeg = camera instanceof THREE.PerspectiveCamera ? camera.fov : 75;
  return (Math.max(1, height) * dpr * 0.5) / Math.tan(THREE.MathUtils.degToRad(fovDeg) * 0.5);
}

function buildVisualContext(
  state: {
    readonly selectedId: string | null;
    readonly hoveredId: string | null;
    readonly hoveredClient: string | null;
    readonly searchQuery: string;
    readonly isDark: boolean;
    readonly ambientMotion: boolean;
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
    ambientMotion: state.ambientMotion,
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

function syncNodePositionsToTexture(batch: BatchedGpuScene, starNodes: readonly StarNode[]) {
  const data = batch.nodeTexData;
  const count = Math.min(batch.nodeCount, starNodes.length);
  for (let i = 0; i < count; i++) {
    const node = starNodes[i];
    const base = i * 4;
    data[base] = node.x ?? 0;
    data[base + 1] = node.y ?? 0;
    data[base + 2] = node.z ?? 0;
    data[base + 3] = node.appliedScale;
  }
  batch.nodeTex.needsUpdate = true;
}

const SCRATCH_COLOR = new THREE.Color();

function syncStylesToGpu(batch: BatchedGpuScene, starNodes: readonly StarNode[], ctx: VisualHighlightContext) {
  const data = batch.nodeTexData;
  const row1Offset = batch.nodeCount * 4;
  const row2Offset = batch.nodeCount * 8;
  const blending = ctx.isDark ? THREE.AdditiveBlending : THREE.NormalBlending;

  for (let i = 0; i < batch.nodeCount; i++) {
    const node = starNodes[i];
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
    node.appliedScale = scaleMult * node.starScale;

    const r0 = i * 4;
    data[r0] = node.x ?? 0;
    data[r0 + 1] = node.y ?? 0;
    data[r0 + 2] = node.z ?? 0;
    data[r0 + 3] = node.appliedScale;

    SCRATCH_COLOR.setHex(starHexFor(node.colorIndex, ctx.isDark));
    const basePointsOpacity = isRaw ? 0.82 : isWs && !isActiveWs ? 0.68 : 0.96;
    const pointsOpacity = dimmed ? 0.1 : highlighted ? 1 : basePointsOpacity;
    const r1 = row1Offset + i * 4;
    data[r1] = SCRATCH_COLOR.r;
    data[r1 + 1] = SCRATCH_COLOR.g;
    data[r1 + 2] = SCRATCH_COLOR.b;
    data[r1 + 3] = pointsOpacity;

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
    const flareOpacity = dimmed ? 0.04 : isPrimaryFocus ? 1 : highlighted ? 0.92 : baseFlareOpacity;
    const coreOpacity = dimmed ? 0.12 : isPrimaryFocus ? 1 : 0.95;
    const sizeBoost = isPrimaryFocus ? 1.24 : 1;

    const r2 = row2Offset + i * 4;
    data[r2] = flareOpacity;
    data[r2 + 1] = coreOpacity;
    data[r2 + 2] = sizeBoost;
    data[r2 + 3] = node.phase;
  }

  batch.nodeTex.needsUpdate = true;

  batch.pointsMat.blending = blending;
  batch.flareMat.blending = blending;
  batch.coreMat.blending = blending;

  if (batch.ribbonMat && batch.linkMetaAttr && batch.linkStyleAttr) {
    batch.ribbonMat.blending = blending;
    const metaArr = batch.linkMetaAttr.array as Float32Array;
    const styleArr = batch.linkStyleAttr.array as Float32Array;

    for (let i = 0; i < batch.links.length; i++) {
      const link = batch.links[i];
      const active = ctx.hasClientSpotlight
        ? ctx.clientHighlightedIds.has(link.sourceId) && ctx.clientHighlightedIds.has(link.targetId)
        : ctx.focusId !== null && (link.sourceId === ctx.focusId || link.targetId === ctx.focusId);

      const base = i * 4;
      metaArr[base] = link.phase;
      if (active) {
        metaArr[base + 1] = 0.72;
        metaArr[base + 2] = 1.2;
        metaArr[base + 3] = ctx.ambientMotion ? 1 : 0;
        styleArr[base] = 0.68;
        styleArr[base + 1] = 1.45;
        styleArr[base + 2] = ctx.isDark ? 0.62 : 0.56;
      } else if (ctx.anySpotlight) {
        metaArr[base + 1] = 0.42;
        metaArr[base + 2] = 3.2;
        metaArr[base + 3] = 0;
        styleArr[base] = 0.32;
        styleArr[base + 1] = 0;
        styleArr[base + 2] = 0.03;
      } else {
        metaArr[base + 1] = 0.42;
        metaArr[base + 2] = 3.2;
        metaArr[base + 3] = ctx.ambientMotion && !link.involvesRaw ? 1 : 0;
        styleArr[base] = link.involvesRaw ? 0.32 : 0.44;
        styleArr[base + 1] = link.involvesRaw ? 1.2 : 1.65;
        styleArr[base + 2] = link.involvesRaw ? (ctx.isDark ? 0.12 : 0.1) : ctx.isDark ? 0.34 : 0.26;
      }
      styleArr[base + 3] = 0;
    }

    batch.linkMetaAttr.needsUpdate = true;
    batch.linkStyleAttr.needsUpdate = true;
  }
}

function buildBatchedGpuScene(
  starNodes: readonly StarNode[],
  starLinks: readonly StarLink[],
  shared: {
    readonly timeUniform: { value: number };
    readonly resolutionUniform: { value: THREE.Vector2 };
    readonly pointScaleUniform: { value: number };
    readonly isDarkUniform: { value: number };
    readonly reducedMotionUniform: { value: number };
    readonly sparkleTex: THREE.CanvasTexture;
    readonly flareTex: THREE.CanvasTexture;
    readonly quadGeo: THREE.PlaneGeometry;
    readonly ribbonBaseGeo: THREE.BufferGeometry;
  },
): BatchedGpuScene | null {
  const nodeCount = starNodes.length;
  if (nodeCount === 0) return null;

  const nodeIndexById = new Map<string, number>();
  const nodeTexData = new Float32Array(nodeCount * NODE_TEX_ROWS * 4);
  const nodeTex = new THREE.DataTexture(nodeTexData, nodeCount, NODE_TEX_ROWS, THREE.RGBAFormat, THREE.FloatType);
  nodeTex.minFilter = THREE.NearestFilter;
  nodeTex.magFilter = THREE.NearestFilter;
  nodeTex.wrapS = THREE.ClampToEdgeWrapping;
  nodeTex.wrapT = THREE.ClampToEdgeWrapping;
  nodeTex.generateMipmaps = false;
  nodeTex.needsUpdate = true;

  // 1. Pre-size merged particle geometry across all stars (1 Draw Call)
  let totalParticles = 0;
  const particleCounts = new Uint16Array(nodeCount);
  const ringCounts = new Uint16Array(nodeCount);

  for (let i = 0; i < nodeCount; i++) {
    const node = starNodes[i];
    nodeIndexById.set(node.id, i);
    const isWs = node.data.kind === "workstream";
    const isActiveWs = isWs && node.data.status === "active";
    const isPage = node.data.kind === "page";
    const core = isActiveWs ? 36 : isWs ? 20 : isPage ? (node.degree >= 2 ? 22 : 14) : 5;
    const ring = isActiveWs ? 18 : 0;
    particleCounts[i] = core;
    ringCounts[i] = ring;
    totalParticles += core + ring;
  }

  const localPositions = new Float32Array(totalParticles * 3);
  const particleMeta = new Float32Array(totalParticles * 4);
  const flareAttrs = new Float32Array(nodeCount * 2);
  const coreAttrs = new Float32Array(nodeCount * 2);

  let pCursor = 0;
  for (let i = 0; i < nodeCount; i++) {
    const node = starNodes[i];
    const rng = createSeededRng(hashString(node.id));
    const isWs = node.data.kind === "workstream";
    const isActiveWs = isWs && node.data.status === "active";
    const isPage = node.data.kind === "page";

    const core = particleCounts[i];
    const ring = ringCounts[i];
    const cloudRadius = computeCloudRadius(node.data, node.isOrphan);
    const basePointSize = isActiveWs ? 2.65 : isWs ? 2.1 : isPage ? 2.0 : 1.5;

    for (let j = 0; j < core; j++) {
      const u = rng();
      const v = rng();
      const theta = u * Math.PI * 2;
      const phi = Math.acos(2 * v - 1);
      const dist = Math.pow(rng(), 1.65) * cloudRadius;
      const p3 = pCursor * 3;
      localPositions[p3] = dist * Math.sin(phi) * Math.cos(theta);
      localPositions[p3 + 1] = dist * Math.cos(phi);
      localPositions[p3 + 2] = dist * Math.sin(phi) * Math.sin(theta);

      const p4 = pCursor * 4;
      particleMeta[p4] = i;
      particleMeta[p4 + 1] = dist < cloudRadius * 0.35 ? 0.55 + rng() * 0.45 : rng() * 0.35;
      particleMeta[p4 + 2] = node.spinSpeed;
      particleMeta[p4 + 3] = basePointSize;
      pCursor++;
    }

    const tilt = (rng() - 0.5) * 0.9 + 0.55;
    const cosT = Math.cos(tilt);
    const sinT = Math.sin(tilt);
    for (let j = 0; j < ring; j++) {
      const angle = (j / ring) * Math.PI * 2 + rng() * 0.25;
      const ringR = cloudRadius * (1.28 + rng() * 0.24);
      const rx = Math.cos(angle) * ringR;
      const rz = Math.sin(angle) * ringR;
      const p3 = pCursor * 3;
      localPositions[p3] = rx;
      localPositions[p3 + 1] = rz * sinT;
      localPositions[p3 + 2] = rz * cosT;

      const p4 = pCursor * 4;
      particleMeta[p4] = i;
      particleMeta[p4 + 1] = 0.25 + rng() * 0.45;
      particleMeta[p4 + 2] = node.spinSpeed;
      particleMeta[p4 + 3] = basePointSize;
      pCursor++;
    }

    const baseFlareSize = isActiveWs ? 19.5 : isWs ? 12.5 : isPage ? (node.isOrphan ? 7.2 : 11.0) : 5.2;
    const baseCoreSize = isActiveWs ? 5.8 : isWs ? 4.3 : isPage ? (node.isOrphan ? 2.9 : 4.0) : 2.2;
    flareAttrs[i * 2] = i;
    flareAttrs[i * 2 + 1] = baseFlareSize;
    coreAttrs[i * 2] = i;
    coreAttrs[i * 2 + 1] = baseCoreSize;
  }

  const pointsGeo = new THREE.BufferGeometry();
  pointsGeo.setAttribute("position", new THREE.BufferAttribute(localPositions, 3));
  pointsGeo.setAttribute("a_meta", new THREE.BufferAttribute(particleMeta, 4));

  const pointsMat = new THREE.ShaderMaterial({
    vertexShader: POINTS_VERTEX_SHADER,
    fragmentShader: POINTS_FRAGMENT_SHADER,
    uniforms: {
      u_nodeTex: { value: nodeTex },
      u_nodeCount: { value: nodeCount },
      u_time: shared.timeUniform,
      u_pointScale: shared.pointScaleUniform,
      u_reducedMotion: shared.reducedMotionUniform,
      u_isDark: shared.isDarkUniform,
      u_map: { value: shared.sparkleTex },
    },
    transparent: true,
    depthWrite: false,
  });
  const pointsMesh = new THREE.Points(pointsGeo, pointsMat);
  pointsMesh.frustumCulled = false;
  pointsMesh.renderOrder = 1;

  // 2. Instanced Flare & Core Billboards (2 Draw Calls total)
  const makeBillboard = (attrs: Float32Array, map: THREE.CanvasTexture, isCore: boolean, renderOrder: number) => {
    const geo = new THREE.InstancedBufferGeometry();
    const quadPos = shared.quadGeo.getAttribute("position");
    const quadUv = shared.quadGeo.getAttribute("uv");
    geo.index = shared.quadGeo.index;
    if (quadPos) geo.setAttribute("position", quadPos);
    if (quadUv) geo.setAttribute("uv", quadUv);
    geo.setAttribute("a_star", new THREE.InstancedBufferAttribute(attrs, 2));
    geo.instanceCount = nodeCount;

    const mat = new THREE.ShaderMaterial({
      vertexShader: BILLBOARD_VERTEX_SHADER,
      fragmentShader: BILLBOARD_FRAGMENT_SHADER,
      uniforms: {
        u_nodeTex: { value: nodeTex },
        u_nodeCount: { value: nodeCount },
        u_time: shared.timeUniform,
        u_reducedMotion: shared.reducedMotionUniform,
        u_isDark: shared.isDarkUniform,
        u_isCore: { value: isCore ? 1 : 0 },
        u_map: { value: map },
      },
      transparent: true,
      depthWrite: false,
      side: THREE.DoubleSide,
    });

    const mesh = new THREE.Mesh(geo, mat);
    mesh.frustumCulled = false;
    mesh.renderOrder = renderOrder;
    return { geo, mat, mesh };
  };

  const flare = makeBillboard(flareAttrs, shared.flareTex, false, 2);
  const core = makeBillboard(coreAttrs, shared.sparkleTex, true, 3);

  // 3. Instanced Flowing Hairline Ribbons (1 Draw Call for all edges)
  let ribbonGeo: THREE.InstancedBufferGeometry | null = null;
  let ribbonMat: THREE.ShaderMaterial | null = null;
  let ribbonMesh: THREE.Mesh | null = null;
  let linkMetaAttr: THREE.InstancedBufferAttribute | null = null;
  let linkStyleAttr: THREE.InstancedBufferAttribute | null = null;

  if (starLinks.length > 0) {
    const endpoints = new Float32Array(starLinks.length * 2);
    for (let i = 0; i < starLinks.length; i++) {
      const l = starLinks[i];
      endpoints[i * 2] = nodeIndexById.get(l.sourceId) ?? 0;
      endpoints[i * 2 + 1] = nodeIndexById.get(l.targetId) ?? 0;
    }
    linkMetaAttr = new THREE.InstancedBufferAttribute(new Float32Array(starLinks.length * 4), 4);
    linkStyleAttr = new THREE.InstancedBufferAttribute(new Float32Array(starLinks.length * 4), 4);

    ribbonGeo = new THREE.InstancedBufferGeometry();
    const ribbonPos = shared.ribbonBaseGeo.getAttribute("position");
    const ribbonT = shared.ribbonBaseGeo.getAttribute("a_t");
    const ribbonSide = shared.ribbonBaseGeo.getAttribute("a_side");
    ribbonGeo.index = shared.ribbonBaseGeo.index;
    if (ribbonPos) ribbonGeo.setAttribute("position", ribbonPos);
    if (ribbonT) ribbonGeo.setAttribute("a_t", ribbonT);
    if (ribbonSide) ribbonGeo.setAttribute("a_side", ribbonSide);
    ribbonGeo.setAttribute("a_endpoints", new THREE.InstancedBufferAttribute(endpoints, 2));
    ribbonGeo.setAttribute("a_linkMeta", linkMetaAttr);
    ribbonGeo.setAttribute("a_linkStyle", linkStyleAttr);
    ribbonGeo.instanceCount = starLinks.length;

    ribbonMat = new THREE.ShaderMaterial({
      vertexShader: RIBBON_VERTEX_SHADER,
      fragmentShader: RIBBON_FRAGMENT_SHADER,
      uniforms: {
        u_nodeTex: { value: nodeTex },
        u_nodeCount: { value: nodeCount },
        u_resolution: shared.resolutionUniform,
        u_time: shared.timeUniform,
        u_isDark: shared.isDarkUniform,
      },
      transparent: true,
      depthWrite: false,
      side: THREE.DoubleSide,
    });

    ribbonMesh = new THREE.Mesh(ribbonGeo, ribbonMat);
    ribbonMesh.frustumCulled = false;
    ribbonMesh.renderOrder = 0;
  }

  const root = new THREE.Group();
  if (ribbonMesh) root.add(ribbonMesh);
  root.add(pointsMesh);
  root.add(flare.mesh);
  root.add(core.mesh);

  // Single per-frame GPU clock tick piggybacking on Three's own render pass (zero extra rAF loops).
  pointsMesh.onBeforeRender = () => {
    shared.timeUniform.value = performance.now() * 0.001;
  };

  return {
    root,
    nodeTex,
    nodeTexData,
    nodeCount,
    links: starLinks,
    pointsMat,
    flareMat: flare.mat,
    coreMat: core.mat,
    ribbonMat,
    linkMetaAttr,
    linkStyleAttr,
    dispose() {
      pointsGeo.dispose();
      pointsMat.dispose();
      flare.geo.dispose();
      flare.mat.dispose();
      core.geo.dispose();
      core.mat.dispose();
      ribbonGeo?.dispose();
      ribbonMat?.dispose();
      nodeTex.dispose();
    },
  };
}

export const Starfield3DCanvas = forwardRef<Starfield3DHandle, Starfield3DCanvasProps>(function Starfield3DCanvas(
  {
    active = true,
    ambientMotion = false,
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
  const batchRef = useRef<BatchedGpuScene | null>(null);
  const nodePoolRef = useRef<Map<string, StarNode>>(new Map());
  const linkPoolRef = useRef<Map<string, StarLink>>(new Map());
  const starNodesRef = useRef<StarNode[]>([]);
  const layoutAnimRafRef = useRef<number | null>(null);
  const zoomAnimRef = useRef<{ rafId: number | null; targetDist: number | null }>({ rafId: null, targetDist: null });
  const renderCtlRef = useRef<{
    wake: (durationMs?: number) => void;
    syncMode: () => void;
  } | null>(null);

  const effectiveAmbient = ambientMotion && !reducedMotion;

  const sharedGpuRef = useRef<{
    readonly timeUniform: { value: number };
    readonly resolutionUniform: { value: THREE.Vector2 };
    readonly pointScaleUniform: { value: number };
    readonly isDarkUniform: { value: number };
    readonly reducedMotionUniform: { value: number };
    sparkleTex: THREE.CanvasTexture | null;
    flareTex: THREE.CanvasTexture | null;
    quadGeo: THREE.PlaneGeometry | null;
    ribbonBaseGeo: THREE.BufferGeometry | null;
  }>({
    timeUniform: { value: 0 },
    resolutionUniform: { value: new THREE.Vector2(Math.max(1, width), Math.max(1, height)) },
    pointScaleUniform: { value: Math.max(1, height) },
    isDarkUniform: { value: isDark ? 1 : 0 },
    reducedMotionUniform: { value: effectiveAmbient ? 0 : 1 },
    sparkleTex: null,
    flareTex: null,
    quadGeo: null,
    ribbonBaseGeo: null,
  });

  const callbacksRef = useRef({ onSelect, onHover });
  const visualStateRef = useRef({
    active,
    ambientMotion: effectiveAmbient,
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
      active,
      ambientMotion: effectiveAmbient,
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
  }, [
    active,
    effectiveAmbient,
    layoutMode,
    autoRotate,
    selectedId,
    hoveredId,
    hoveredClient,
    searchQuery,
    isDark,
    reducedMotion,
    adjacency,
  ]);

  function cancelZoomAnimation() {
    if (zoomAnimRef.current.rafId !== null) {
      cancelAnimationFrame(zoomAnimRef.current.rafId);
      zoomAnimRef.current.rafId = null;
    }
    zoomAnimRef.current.targetDist = null;
  }

  function fitCameraToStars(duration: number) {
    const graph = graphRef.current;
    const allNodes = starNodesRef.current;
    if (!graph || allNodes.length === 0) return;

    let minX = Infinity;
    let maxX = -Infinity;
    let minY = Infinity;
    let maxY = -Infinity;
    let minZ = Infinity;
    let maxZ = -Infinity;

    for (const n of allNodes) {
      const x = n.x ?? 0;
      const y = n.y ?? 0;
      const z = n.z ?? 0;
      if (x < minX) minX = x;
      if (x > maxX) maxX = x;
      if (y < minY) minY = y;
      if (y > maxY) maxY = y;
      if (z < minZ) minZ = z;
      if (z > maxZ) maxZ = z;
    }

    const cx = (minX + maxX) * 0.5;
    const cy = (minY + maxY) * 0.5;
    const cz = (minZ + maxZ) * 0.5;
    const radius = Math.max(42, Math.hypot(maxX - minX, maxY - minY, maxZ - minZ) * 0.5);

    const camera = graph.camera();
    const res = sharedGpuRef.current.resolutionUniform.value;
    const aspect = Math.max(0.5, res.x / Math.max(1, res.y));
    const vFovRad = THREE.MathUtils.degToRad(camera instanceof THREE.PerspectiveCamera ? camera.fov : 75);
    const hFovRad = 2 * Math.atan(Math.tan(vFovRad * 0.5) * aspect);
    const halfMinFov = Math.min(vFovRad, hFovRad) * 0.5;
    const dist = Math.min(540, Math.max(145, (radius / Math.sin(Math.max(0.2, halfMinFov))) * 1.04));

    renderCtlRef.current?.wake(duration + 140);
    graph.cameraPosition({ x: cx, y: cy + dist * 0.11, z: cz + dist }, { x: cx, y: cy, z: cz }, duration);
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
          renderCtlRef.current?.wake(140);
          return;
        }

        if (zoomAnimRef.current.rafId !== null) {
          cancelAnimationFrame(zoomAnimRef.current.rafId);
        }

        const startDist = currentDist;
        const startAt = performance.now();
        const duration = 200;
        renderCtlRef.current?.wake(duration + 140);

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
        cancelZoomAnimation();
        fitCameraToStars(visualStateRef.current.reducedMotion ? 0 : 440);
      },
      getNodeScreenCoords(id: string) {
        const graph = graphRef.current;
        if (!graph) return null;
        const target = starNodesRef.current.find((n) => n.id === id);
        if (!target || typeof target.x !== "number" || typeof target.y !== "number" || typeof target.z !== "number") {
          return null;
        }
        const projected = new THREE.Vector3(target.x, target.y, target.z).project(graph.camera());
        if (projected.z < -1 || projected.z > 1) {
          return null;
        }
        const res = sharedGpuRef.current.resolutionUniform.value;
        return {
          x: (projected.x * 0.5 + 0.5) * res.x,
          y: (-projected.y * 0.5 + 0.5) * res.y,
        };
      },
    }),
    [],
  );

  // Mount ForceGraph3D as a headless layout + camera/orbit host; all rendering and picking run on GPU-batched layers.
  useEffect(() => {
    const el = mountRef.current;
    if (!el) return;

    const shared = sharedGpuRef.current;
    shared.sparkleTex = createSparkleTexture();
    shared.flareTex = createStarFlareTexture();
    shared.quadGeo = new THREE.PlaneGeometry(1, 1);
    shared.ribbonBaseGeo = createRibbonBaseGeometry(20);

    const graph = new ForceGraph3D(el, {
      controlType: "orbit",
      rendererConfig: {
        antialias: true,
        alpha: true,
        powerPreference: "default",
      },
    });

    let engineRunning = false;
    let isInteracting = false;
    let idleTimerId: number | null = null;
    let wakeUntil = 0;
    let lastHoverId: string | null = null;
    let lastHoverCheckAt = 0;
    let pointerDownPos: { x: number; y: number } | null = null;

    const setHovered = (nextId: string | null) => {
      if (nextId === lastHoverId) return;
      lastHoverId = nextId;
      el.style.cursor = nextId ? "pointer" : "";
      callbacksRef.current.onHover(nextId);
    };

    const clearIdleTimer = () => {
      if (idleTimerId !== null) {
        window.clearTimeout(idleTimerId);
        idleTimerId = null;
      }
      wakeUntil = 0;
    };

    const isContinuous = () => {
      const s = visualStateRef.current;
      return s.active && !document.hidden && s.ambientMotion;
    };

    const scheduleIdlePause = () => {
      if (idleTimerId !== null) {
        window.clearTimeout(idleTimerId);
        idleTimerId = null;
      }
      const remaining = Math.max(0, wakeUntil - performance.now());
      idleTimerId = window.setTimeout(() => {
        idleTimerId = null;
        if (!visualStateRef.current.active || document.hidden) {
          graph.pauseAnimation();
          return;
        }
        if (isContinuous() || isInteracting || engineRunning) {
          return;
        }
        if (performance.now() < wakeUntil - 8) {
          scheduleIdlePause();
          return;
        }
        graph.pauseAnimation();
      }, remaining);
    };

    const wake = (durationMs = 180) => {
      if (!visualStateRef.current.active || document.hidden) return;
      graph.resumeAnimation();
      if (isContinuous()) {
        clearIdleTimer();
        return;
      }
      const nextUntil = performance.now() + Math.max(80, durationMs);
      if (nextUntil > wakeUntil) {
        wakeUntil = nextUntil;
      }
      scheduleIdlePause();
    };

    const syncMode = () => {
      if (!visualStateRef.current.active || document.hidden) {
        clearIdleTimer();
        setHovered(null);
        pointerDownPos = null;
        graph.pauseAnimation();
        return;
      }
      if (isContinuous()) {
        clearIdleTimer();
        graph.resumeAnimation();
      } else {
        wake(180);
      }
    };

    renderCtlRef.current = { wake, syncMode };

    graph
      .backgroundColor("rgba(0,0,0,0)")
      .showNavInfo(false)
      .nodeVisibility(false)
      .linkVisibility(false)
      .enablePointerInteraction(false)
      .enableNodeDrag(false)
      .d3AlphaDecay(0.036)
      .d3VelocityDecay(0.35)
      .warmupTicks(45)
      .cooldownTicks(110)
      .onEngineTick(() => {
        engineRunning = true;
        if (batchRef.current) {
          syncNodePositionsToTexture(batchRef.current, starNodesRef.current);
        }
        wake(260);
      })
      .onEngineStop(() => {
        engineRunning = false;
        if (batchRef.current) {
          syncNodePositionsToTexture(batchRef.current, starNodesRef.current);
        }
        wake(160);
      });

    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const renderer = graph.renderer();
    renderer.setPixelRatio(dpr);
    renderer.setClearColor(0x000000, 0);
    shared.pointScaleUniform.value = computePointScale(shared.resolutionUniform.value.y, dpr, graph.camera());

    const controls = graph.controls() as unknown as OrbitControlsLike;
    controls.enableDamping = true;
    controls.dampingFactor = 0.08;
    controls.rotateSpeed = 0.72;
    controls.zoomSpeed = 0.9;
    controls.minDistance = 60;
    controls.maxDistance = 680;
    controls.autoRotate = visualStateRef.current.autoRotate && visualStateRef.current.ambientMotion;
    controls.autoRotateSpeed = 0.4;

    const onControlStart = () => {
      isInteracting = true;
      wake(500);
    };
    const onControlChange = () => {
      wake(460);
    };
    const onControlEnd = () => {
      isInteracting = false;
      wake(460);
    };
    controls.addEventListener?.("start", onControlStart);
    controls.addEventListener?.("change", onControlChange);
    controls.addEventListener?.("end", onControlEnd);

    const linkForce = graph.d3Force("link") as unknown as LinkForceLike | undefined;
    linkForce?.distance?.((link) => (link.involvesRaw ? 64 : link.involvesWs ? 76 : 58));
    linkForce?.strength?.((link) => (link.involvesRaw ? 0.34 : 0.56));

    const chargeForce = graph.d3Force("charge") as unknown as ChargeForceLike | undefined;
    chargeForce?.strength?.((node) => (node.data.kind === "workstream" ? -135 : node.data.kind === "page" ? -72 : -22));
    chargeForce?.theta?.(0.92);
    chargeForce?.distanceMax?.(290);

    graph.cameraPosition({ x: 0, y: 36, z: 320 });
    graphRef.current = graph;

    // Analytic ray-vs-sphere picking over node centers: ~0.015 ms per hover instead of per-particle Three.js raycasting.
    const raycaster = new THREE.Raycaster();
    const ndc = new THREE.Vector2();

    const pickStarAt = (clientX: number, clientY: number): string | null => {
      const rect = el.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) return null;
      ndc.x = ((clientX - rect.left) / rect.width) * 2 - 1;
      ndc.y = -((clientY - rect.top) / rect.height) * 2 + 1;
      raycaster.setFromCamera(ndc, graph.camera());

      const { origin, direction } = raycaster.ray;
      const ox = origin.x;
      const oy = origin.y;
      const oz = origin.z;
      const dx = direction.x;
      const dy = direction.y;
      const dz = direction.z;

      let bestId: string | null = null;
      let bestT = Infinity;

      const list = starNodesRef.current;
      for (let i = 0; i < list.length; i++) {
        const node = list[i];
        const vx = (node.x ?? 0) - ox;
        const vy = (node.y ?? 0) - oy;
        const vz = (node.z ?? 0) - oz;
        const t = vx * dx + vy * dy + vz * dz;
        if (t <= 0 || t >= bestT) continue;
        const perpSq = vx * vx + vy * vy + vz * vz - t * t;
        const r = node.hitRadius * node.appliedScale;
        if (perpSq <= r * r) {
          bestT = t;
          bestId = node.id;
        }
      }
      return bestId;
    };

    const onPointerMove = (ev: PointerEvent) => {
      if (ev.buttons !== 0) {
        setHovered(null);
        return;
      }
      const now = performance.now();
      if (now - lastHoverCheckAt < 20) return;
      lastHoverCheckAt = now;
      setHovered(pickStarAt(ev.clientX, ev.clientY));
    };

    const onPointerLeave = () => {
      pointerDownPos = null;
      setHovered(null);
    };

    const onPointerDown = (ev: PointerEvent) => {
      if (ev.button !== 0) return;
      pointerDownPos = { x: ev.clientX, y: ev.clientY };
    };

    const onPointerUp = (ev: PointerEvent) => {
      if (ev.button !== 0 || !pointerDownPos) return;
      const moved = Math.hypot(ev.clientX - pointerDownPos.x, ev.clientY - pointerDownPos.y);
      pointerDownPos = null;
      if (moved > 5) return;
      const hitId = pickStarAt(ev.clientX, ev.clientY);
      callbacksRef.current.onSelect(hitId);
    };

    const onWheel = () => {
      wake(480);
    };

    el.addEventListener("pointermove", onPointerMove, { passive: true });
    el.addEventListener("pointerleave", onPointerLeave, { passive: true });
    el.addEventListener("pointerdown", onPointerDown, { passive: true });
    el.addEventListener("pointerup", onPointerUp, { passive: true });
    el.addEventListener("wheel", onWheel, { passive: true });

    const onVisibility = () => {
      syncMode();
    };
    document.addEventListener("visibilitychange", onVisibility);
    syncMode();

    const nodePool = nodePoolRef.current;
    const linkPool = linkPoolRef.current;
    const zoomAnim = zoomAnimRef.current;

    return () => {
      document.removeEventListener("visibilitychange", onVisibility);
      controls.removeEventListener?.("start", onControlStart);
      controls.removeEventListener?.("change", onControlChange);
      controls.removeEventListener?.("end", onControlEnd);
      el.removeEventListener("pointermove", onPointerMove);
      el.removeEventListener("pointerleave", onPointerLeave);
      el.removeEventListener("pointerdown", onPointerDown);
      el.removeEventListener("pointerup", onPointerUp);
      el.removeEventListener("wheel", onWheel);
      el.style.cursor = "";
      clearIdleTimer();
      renderCtlRef.current = null;
      if (layoutAnimRafRef.current !== null) cancelAnimationFrame(layoutAnimRafRef.current);
      if (zoomAnim.rafId !== null) cancelAnimationFrame(zoomAnim.rafId);

      if (batchRef.current) {
        graph.scene().remove(batchRef.current.root);
        batchRef.current.dispose();
        batchRef.current = null;
      }
      nodePool.clear();
      linkPool.clear();
      graph._destructor();
      shared.sparkleTex?.dispose();
      shared.flareTex?.dispose();
      shared.quadGeo?.dispose();
      shared.ribbonBaseGeo?.dispose();
      shared.sparkleTex = null;
      shared.flareTex = null;
      shared.quadGeo = null;
      shared.ribbonBaseGeo = null;
      graphRef.current = null;
    };
  }, []);

  // Synchronize continuous vs on-demand rendering whenever route visibility or ambient motion toggles.
  useEffect(() => {
    renderCtlRef.current?.syncMode();
  }, [active, effectiveAmbient]);

  // Resize renderer, ribbon resolution uniform, and particle attenuation scale when viewport changes.
  useEffect(() => {
    const graph = graphRef.current;
    if (!graph || width <= 0 || height <= 0) return;
    const shared = sharedGpuRef.current;
    shared.resolutionUniform.value.set(width, height);
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    graph.renderer().setPixelRatio(dpr);
    graph.width(width).height(height);
    shared.pointScaleUniform.value = computePointScale(height, dpr, graph.camera());
    renderCtlRef.current?.wake(160);
  }, [width, height]);

  // Rebuild GPU-batched layers when the visible dataset changes while preserving node positions across filters.
  useEffect(() => {
    const graph = graphRef.current;
    const shared = sharedGpuRef.current;
    if (!graph || !shared.sparkleTex || !shared.flareTex || !shared.quadGeo || !shared.ribbonBaseGeo) return;

    const wsList = nodes.filter((n) => n.kind === "workstream");
    const pageList = nodes.filter((n) => n.kind === "page");
    const rawList = nodes.filter((n) => n.kind === "raw");

    const wsIndex = new Map(wsList.map((n, i) => [n.id, i]));
    const pageIndex = new Map(pageList.map((n, i) => [n.id, i]));
    const rawIndex = new Map(rawList.map((n, i) => [n.id, i]));

    const starNodes: StarNode[] = nodes.map((data) => {
      const degree = adjacency.get(data.id)?.size ?? 0;
      const isOrphan = data.kind === "page" && degree === 0;
      const starScale = computeStarScale(data, degree);
      const hitRadius = Math.max(4.5, computeCloudRadius(data, isOrphan) * 1.15);

      const existing = nodePoolRef.current.get(data.id);
      if (existing) {
        existing.data = data;
        existing.degree = degree;
        existing.isOrphan = isOrphan;
        existing.starScale = starScale;
        existing.hitRadius = hitRadius;
        return existing;
      }

      const seedHash = hashString(data.id);
      const rng = createSeededRng(seedHash ^ 0x9e3779b9);
      const colorIndex = seedHash % DARK_STAR_COLORS.length;
      const isActiveWs = data.kind === "workstream" && data.status === "active";
      const isPage = data.kind === "page";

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
        phase: rng() * Math.PI * 2,
        spinSpeed: (isActiveWs ? 0.32 : isPage ? 0.24 : 0.16) * (rng() > 0.5 ? 1 : -1),
        data,
        degree,
        isOrphan,
        starScale,
        appliedScale: starScale,
        hitRadius,
        x: seed.x,
        y: seed.y,
        z: seed.z,
      };
      nodePoolRef.current.set(data.id, created);
      return created;
    });

    const nodeById = new Map(starNodes.map((n) => [n.id, n]));
    const starLinks: StarLink[] = [];
    for (const e of edges) {
      const s = nodeById.get(e.source);
      const t = nodeById.get(e.target);
      if (!s || !t) continue;
      const id = `${e.source}->${e.target}`;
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
        phase: (hashString(id) % 1000) / 1000,
        source: s,
        target: t,
        involvesRaw: s.data.kind === "raw" || t.data.kind === "raw",
        involvesWs: s.data.kind === "workstream" || t.data.kind === "workstream",
      };
      linkPoolRef.current.set(id, created);
      starLinks.push(created);
    }

    starNodesRef.current = starNodes;
    graph.graphData({ nodes: starNodes, links: starLinks });

    if (batchRef.current) {
      graph.scene().remove(batchRef.current.root);
      batchRef.current.dispose();
      batchRef.current = null;
    }

    const nextBatch = buildBatchedGpuScene(starNodes, starLinks, {
      timeUniform: shared.timeUniform,
      resolutionUniform: shared.resolutionUniform,
      pointScaleUniform: shared.pointScaleUniform,
      isDarkUniform: shared.isDarkUniform,
      reducedMotionUniform: shared.reducedMotionUniform,
      sparkleTex: shared.sparkleTex,
      flareTex: shared.flareTex,
      quadGeo: shared.quadGeo,
      ribbonBaseGeo: shared.ribbonBaseGeo,
    });

    if (nextBatch) {
      const ctx = buildVisualContext(visualStateRef.current, starNodes);
      syncStylesToGpu(nextBatch, starNodes, ctx);
      graph.scene().add(nextBatch.root);
      batchRef.current = nextBatch;
      renderCtlRef.current?.wake(480);
    }
  }, [nodes, edges, adjacency]);

  // Morph smoothly between 3D spatial layouts: constellation / sphere / layered.
  useEffect(() => {
    const graph = graphRef.current;
    const allNodes = starNodesRef.current;
    if (!graph || allNodes.length === 0) return;

    if (layoutMode === "constellation") {
      for (const n of allNodes) {
        n.fx = undefined;
        n.fy = undefined;
        n.fz = undefined;
      }
      renderCtlRef.current?.wake(600);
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
      if (batchRef.current) {
        syncNodePositionsToTexture(batchRef.current, allNodes);
      }
      renderCtlRef.current?.wake(160);
      return;
    }

    const starts = new Map(allNodes.map((n) => [n.id, { x: n.x ?? 0, y: n.y ?? 0, z: n.z ?? 0 }]));
    const startAt = performance.now();
    const duration = 520;
    renderCtlRef.current?.wake(duration + 160);

    // Pin nodes before morphing so the layout transition uploads positions directly without reheating d3 forces.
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
      if (batchRef.current) {
        syncNodePositionsToTexture(batchRef.current, allNodes);
      }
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

  // Synchronize spotlight, hover, search, theme, ambient motion, and auto-rotate to the GPU buffers.
  useEffect(() => {
    const graph = graphRef.current;
    if (!graph) return;

    const shared = sharedGpuRef.current;
    shared.isDarkUniform.value = isDark ? 1 : 0;
    shared.reducedMotionUniform.value = effectiveAmbient ? 0 : 1;

    const ctx = buildVisualContext(
      { selectedId, hoveredId, hoveredClient, searchQuery, isDark, ambientMotion: effectiveAmbient, adjacency },
      starNodesRef.current,
    );

    const controls = graph.controls() as unknown as OrbitControlsLike;
    controls.autoRotate =
      autoRotate && effectiveAmbient && !ctx.focusId && !ctx.hasClientSpotlight && ctx.queryNeedle.length === 0;

    if (batchRef.current) {
      syncStylesToGpu(batchRef.current, starNodesRef.current, ctx);
    }
    renderCtlRef.current?.wake(160);
  }, [
    nodes,
    edges,
    adjacency,
    autoRotate,
    selectedId,
    hoveredId,
    hoveredClient,
    searchQuery,
    isDark,
    effectiveAmbient,
  ]);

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

    const flyDuration = reducedMotion ? 0 : 480;
    renderCtlRef.current?.wake(flyDuration + 160);
    graph.cameraPosition(
      {
        x: target.x + dirX * distance,
        y: target.y + dirY * distance + 14,
        z: target.z + dirZ * distance,
      },
      { x: target.x, y: target.y, z: target.z },
      flyDuration,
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
    const turnDuration = reducedMotion ? 0 : 460;
    renderCtlRef.current?.wake(turnDuration + 160);
    graph.cameraPosition(
      {
        x: (cx / len) * currentDist,
        y: (cy / len) * currentDist + 24,
        z: (cz / len) * currentDist,
      },
      { x: 0, y: 0, z: 0 },
      turnDuration,
    );
  }, [hoveredClient, selectedId, reducedMotion]);

  return <div ref={mountRef} className="relative z-[1] size-full cursor-grab active:cursor-grabbing" />;
});
