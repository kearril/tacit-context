import { type RefObject, useEffect, useRef } from "react";

const VERTEX_SHADER = `#version 300 es
in vec2 a_pos;
void main() {
  gl_Position = vec4(a_pos, 0.0, 1.0);
}
`;

const FRAGMENT_SHADER = `#version 300 es
precision highp float;

uniform vec2 u_res;
uniform float u_dpr;
uniform float u_interactive;

uniform vec4 u_baseDot;
uniform vec4 u_glowA;
uniform vec4 u_glowB;

uniform vec2 u_mouse;
uniform float u_mouseEnergy;
uniform vec2 u_trail[8];
uniform float u_trailAge[8];
uniform vec4 u_ripples[4];

out vec4 outColor;

void main() {
  vec2 px = vec2(gl_FragCoord.x, u_res.y - gl_FragCoord.y) / u_dpr;
  float gap = 24.0;
  vec2 baseCell = floor(px / gap);

  float dotAlpha = 0.0;
  vec4 dotColor = u_baseDot;

  for (int oy = -1; oy <= 1; oy++) {
    for (int ox = -1; ox <= 1; ox++) {
      vec2 cell = baseCell + vec2(float(ox), float(oy));
      vec2 anchor = (cell + 0.5) * gap;
      vec2 pos = anchor;
      float r = 1.12;
      vec4 thisCol = u_baseDot;

      if (u_interactive > 0.001) {
        vec2 toMouse = anchor - u_mouse;
        float distM = length(toMouse);

        float waveSum = 0.0;
        vec2 waveOffset = vec2(0.0);
        for (int k = 0; k < 4; k++) {
          vec4 rp = u_ripples[k];
          if (rp.w <= 0.001 || rp.z < 0.0 || rp.z > 2.2) continue;
          vec2 dr = anchor - rp.xy;
          float dR = length(dr);
          float front = rp.z * 260.0;
          float env = exp(-pow((dR - front) / 42.0, 2.0)) * exp(-rp.z * 1.35) * rp.w;
          float osc = sin((dR - front) * 0.105);
          vec2 rDir = dR > 0.001 ? dr / dR : vec2(0.0);
          waveOffset += rDir * (osc * env * 5.8 * u_interactive);
          waveSum = max(waveSum, env * (0.5 + 0.5 * osc));
        }

        // Magnetic attraction breath + trailing shimmer + click ripples
        float rad = 166.0;
        float inf = smoothstep(rad, 0.0, distM);
        vec2 dir = distM > 0.001 ? toMouse / distM : vec2(0.0);
        pos -= dir * (inf * (1.0 - inf) * 14.5 * u_interactive * mix(0.24, 1.0, u_mouseEnergy));
        pos += waveOffset;

        float glow = inf * 0.78 * u_mouseEnergy;
        for (int t = 0; t < 8; t++) {
          float ta = u_trailAge[t];
          if (ta >= 0.0 && ta < 1.15) {
            float td = length(anchor - u_trail[t]);
            float ti = smoothstep(96.0, 0.0, td) * (1.0 - ta / 1.15);
            glow = max(glow, ti * 0.64);
          }
        }

        float toneMix = clamp(max(glow * 0.85, waveSum * 0.92) * u_interactive, 0.0, 1.0);
        r = 1.12 + max(glow * 0.68, waveSum * 0.72) * u_interactive;
        vec4 accent = mix(u_glowA, u_glowB, clamp(waveSum * 0.72 + (1.0 - inf) * 0.35, 0.0, 1.0));
        thisCol = mix(u_baseDot, accent, toneMix);
      }

      float d = length(px - pos);
      float aa = 0.75 / u_dpr;
      float a = 1.0 - smoothstep(r - aa, r + aa, d);
      if (a > dotAlpha) {
        dotAlpha = a;
        dotColor = thisCol;
      }
    }
  }

  float outA = dotAlpha * dotColor.a;
  outColor = vec4(dotColor.rgb * outA, outA);
}
`;

interface Uniforms {
  readonly res: WebGLUniformLocation | null;
  readonly dpr: WebGLUniformLocation | null;
  readonly interactive: WebGLUniformLocation | null;
  readonly baseDot: WebGLUniformLocation | null;
  readonly glowA: WebGLUniformLocation | null;
  readonly glowB: WebGLUniformLocation | null;
  readonly mouse: WebGLUniformLocation | null;
  readonly mouseEnergy: WebGLUniformLocation | null;
  readonly trail: WebGLUniformLocation | null;
  readonly trailAge: WebGLUniformLocation | null;
  readonly ripples: WebGLUniformLocation | null;
}

interface InteractiveDotGridProps {
  readonly containerRef: RefObject<HTMLDivElement | null>;
  readonly active?: boolean;
  readonly isDark: boolean;
  readonly reducedMotion: boolean;
  readonly onFallback?: () => void;
}

function compileShader(gl: WebGL2RenderingContext, type: number, src: string): WebGLShader | null {
  const shader = gl.createShader(type);
  if (!shader) return null;
  gl.shaderSource(shader, src);
  gl.compileShader(shader);
  if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
    gl.deleteShader(shader);
    return null;
  }
  return shader;
}

function createProgram(gl: WebGL2RenderingContext): WebGLProgram | null {
  const vs = compileShader(gl, gl.VERTEX_SHADER, VERTEX_SHADER);
  const fs = compileShader(gl, gl.FRAGMENT_SHADER, FRAGMENT_SHADER);
  if (!vs || !fs) {
    if (vs) gl.deleteShader(vs);
    if (fs) gl.deleteShader(fs);
    return null;
  }
  const program = gl.createProgram();
  if (!program) {
    gl.deleteShader(vs);
    gl.deleteShader(fs);
    return null;
  }
  gl.attachShader(program, vs);
  gl.attachShader(program, fs);
  gl.linkProgram(program);
  gl.deleteShader(vs);
  gl.deleteShader(fs);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
    gl.deleteProgram(program);
    return null;
  }
  return program;
}

export function InteractiveDotGrid({
  containerRef,
  active = true,
  isDark,
  reducedMotion,
  onFallback,
}: InteractiveDotGridProps) {
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const activeRef = useRef(active);
  const themeRef = useRef(isDark);
  const reducedRef = useRef(reducedMotion);
  const ctlRef = useRef<{ syncAndKick: () => void; stop: () => void } | null>(null);

  useEffect(() => {
    activeRef.current = active;
    themeRef.current = isDark;
    reducedRef.current = reducedMotion;
    if (active) {
      ctlRef.current?.syncAndKick();
    } else {
      ctlRef.current?.stop();
    }
  }, [active, isDark, reducedMotion]);

  useEffect(() => {
    const canvas = canvasRef.current;
    const container = containerRef.current;
    if (!canvas || !container || typeof WebGL2RenderingContext === "undefined") {
      onFallback?.();
      return;
    }

    const gl = canvas.getContext("webgl2", {
      alpha: true,
      antialias: false,
      depth: false,
      stencil: false,
      powerPreference: "low-power",
      premultipliedAlpha: true,
    });
    if (!gl) {
      onFallback?.();
      return;
    }

    const program = createProgram(gl);
    if (!program) {
      onFallback?.();
      return;
    }

    const vao = gl.createVertexArray();
    const vbo = gl.createBuffer();
    gl.bindVertexArray(vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    const posLoc = gl.getAttribLocation(program, "a_pos");
    gl.enableVertexAttribArray(posLoc);
    gl.vertexAttribPointer(posLoc, 2, gl.FLOAT, false, 0, 0);
    gl.bindVertexArray(null);

    const uniforms: Uniforms = {
      res: gl.getUniformLocation(program, "u_res"),
      dpr: gl.getUniformLocation(program, "u_dpr"),
      interactive: gl.getUniformLocation(program, "u_interactive"),
      baseDot: gl.getUniformLocation(program, "u_baseDot"),
      glowA: gl.getUniformLocation(program, "u_glowA"),
      glowB: gl.getUniformLocation(program, "u_glowB"),
      mouse: gl.getUniformLocation(program, "u_mouse"),
      mouseEnergy: gl.getUniformLocation(program, "u_mouseEnergy"),
      trail: gl.getUniformLocation(program, "u_trail"),
      trailAge: gl.getUniformLocation(program, "u_trailAge"),
      ripples: gl.getUniformLocation(program, "u_ripples"),
    };

    const mouse = { x: -9999, y: -9999, targetX: -9999, targetY: -9999, inside: false, energy: 0 };
    const trailPos = new Float32Array(16).fill(-9999);
    const trailAge = new Float32Array(8).fill(-1);
    let trailIdx = 0;
    let lastTrailAt = 0;

    const ripples = new Float32Array(16);
    for (let i = 0; i < 4; i++) {
      ripples[i * 4 + 2] = -1;
    }
    let rippleIdx = 0;

    let dpr = Math.min(window.devicePixelRatio || 1, 2);
    let rafId: number | null = null;
    let lastFrameAt = performance.now();
    let disposed = false;

    const syncCanvasSize = () => {
      const width = container.clientWidth;
      const height = container.clientHeight;
      if (width <= 0 || height <= 0) return;
      dpr = Math.min(window.devicePixelRatio || 1, 2);
      const w = Math.max(1, Math.round(width * dpr));
      const h = Math.max(1, Math.round(height * dpr));
      if (canvas.width !== w || canvas.height !== h) {
        canvas.width = w;
        canvas.height = h;
      }
    };

    const renderFrame = (now: number) => {
      rafId = null;
      if (disposed || document.hidden || !activeRef.current) return;
      const dt = Math.min(0.05, Math.max(0.001, (now - lastFrameAt) / 1000));
      lastFrameAt = now;

      const reduced = reducedRef.current;
      let active = false;

      if (!reduced) {
        const targetEnergy = mouse.inside ? 1 : 0;
        const energyLerp = 1 - Math.exp(-dt * (mouse.inside ? 9 : 4.2));
        mouse.energy += (targetEnergy - mouse.energy) * energyLerp;
        if (Math.abs(targetEnergy - mouse.energy) > 0.004) {
          active = true;
        } else {
          mouse.energy = targetEnergy;
        }

        if (mouse.inside || mouse.energy > 0.004) {
          const posLerp = 1 - Math.exp(-dt * 18);
          const dx = mouse.targetX - mouse.x;
          const dy = mouse.targetY - mouse.y;
          mouse.x += dx * posLerp;
          mouse.y += dy * posLerp;
          if (Math.hypot(dx, dy) > 0.25) {
            active = true;
          }
        }

        for (let i = 0; i < 8; i++) {
          if (trailAge[i] >= 0) {
            trailAge[i] += dt;
            if (trailAge[i] >= 1.15) {
              trailAge[i] = -1;
            } else {
              active = true;
            }
          }
        }

        for (let i = 0; i < 4; i++) {
          const base = i * 4;
          if (ripples[base + 2] >= 0 && ripples[base + 3] > 0.001) {
            ripples[base + 2] += dt;
            if (ripples[base + 2] >= 2.2) {
              ripples[base + 2] = -1;
              ripples[base + 3] = 0;
            } else {
              active = true;
            }
          }
        }
      }

      if (canvas.width <= 0 || canvas.height <= 0) return;

      gl.viewport(0, 0, canvas.width, canvas.height);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);

      gl.useProgram(program);
      gl.bindVertexArray(vao);

      gl.uniform2f(uniforms.res, canvas.width, canvas.height);
      gl.uniform1f(uniforms.dpr, dpr);
      gl.uniform1f(uniforms.interactive, reduced ? 0 : 1);

      if (themeRef.current) {
        gl.uniform4f(uniforms.baseDot, 0.56, 0.65, 0.8, 0.26);
        gl.uniform4f(uniforms.glowA, 0.48, 0.72, 1.0, 0.88);
        gl.uniform4f(uniforms.glowB, 0.67, 0.58, 0.99, 0.86);
      } else {
        gl.uniform4f(uniforms.baseDot, 0.58, 0.65, 0.75, 0.38);
        gl.uniform4f(uniforms.glowA, 0.24, 0.49, 0.91, 0.88);
        gl.uniform4f(uniforms.glowB, 0.48, 0.4, 0.89, 0.84);
      }

      gl.uniform2f(uniforms.mouse, mouse.x, mouse.y);
      gl.uniform1f(uniforms.mouseEnergy, mouse.energy);
      gl.uniform2fv(uniforms.trail, trailPos);
      gl.uniform1fv(uniforms.trailAge, trailAge);
      gl.uniform4fv(uniforms.ripples, ripples);

      gl.drawArrays(gl.TRIANGLES, 0, 3);
      gl.bindVertexArray(null);

      if (active) {
        rafId = requestAnimationFrame(renderFrame);
      }
    };

    const stop = () => {
      if (rafId !== null) {
        cancelAnimationFrame(rafId);
        rafId = null;
      }
      mouse.inside = false;
      mouse.energy = 0;
      mouse.x = -9999;
      mouse.y = -9999;
      mouse.targetX = -9999;
      mouse.targetY = -9999;
      trailAge.fill(-1);
      for (let i = 0; i < 4; i++) {
        ripples[i * 4 + 2] = -1;
        ripples[i * 4 + 3] = 0;
      }
    };

    const schedule = () => {
      if (disposed || document.hidden || !activeRef.current || rafId !== null) return;
      lastFrameAt = performance.now();
      rafId = requestAnimationFrame(renderFrame);
    };

    ctlRef.current = {
      syncAndKick() {
        syncCanvasSize();
        schedule();
      },
      stop,
    };

    const onPointerMove = (ev: PointerEvent) => {
      if (reducedRef.current) return;
      const rect = container.getBoundingClientRect();
      const x = ev.clientX - rect.left;
      const y = ev.clientY - rect.top;
      if (!mouse.inside) {
        mouse.x = x;
        mouse.y = y;
      }
      mouse.targetX = x;
      mouse.targetY = y;
      mouse.inside = true;

      const now = performance.now();
      if (now - lastTrailAt > 42) {
        lastTrailAt = now;
        trailPos[trailIdx * 2] = x;
        trailPos[trailIdx * 2 + 1] = y;
        trailAge[trailIdx] = 0;
        trailIdx = (trailIdx + 1) % 8;
      }
      schedule();
    };

    const onPointerLeave = () => {
      mouse.inside = false;
      schedule();
    };

    const onPointerDown = (ev: PointerEvent) => {
      if (reducedRef.current) return;
      const rect = container.getBoundingClientRect();
      const x = ev.clientX - rect.left;
      const y = ev.clientY - rect.top;
      const base = rippleIdx * 4;
      ripples[base] = x;
      ripples[base + 1] = y;
      ripples[base + 2] = 0;
      ripples[base + 3] = 1;
      rippleIdx = (rippleIdx + 1) % 4;
      schedule();
    };

    const onVisibility = () => {
      if (!document.hidden) schedule();
    };

    const onContextLost = (ev: Event) => {
      ev.preventDefault();
      onFallback?.();
    };

    const onResize = () => {
      syncCanvasSize();
      schedule();
    };

    container.addEventListener("pointermove", onPointerMove, { passive: true });
    container.addEventListener("pointerleave", onPointerLeave, { passive: true });
    container.addEventListener("pointerdown", onPointerDown, { passive: true });
    document.addEventListener("visibilitychange", onVisibility);
    canvas.addEventListener("webglcontextlost", onContextLost);

    const ro = typeof ResizeObserver !== "undefined" ? new ResizeObserver(onResize) : null;
    ro?.observe(container);

    syncCanvasSize();
    schedule();

    return () => {
      disposed = true;
      ctlRef.current = null;
      stop();
      ro?.disconnect();
      container.removeEventListener("pointermove", onPointerMove);
      container.removeEventListener("pointerleave", onPointerLeave);
      container.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("visibilitychange", onVisibility);
      canvas.removeEventListener("webglcontextlost", onContextLost);
      gl.deleteBuffer(vbo);
      gl.deleteVertexArray(vao);
      gl.deleteProgram(program);
    };
  }, [containerRef, onFallback]);

  return (
    <canvas ref={canvasRef} aria-hidden="true" className="pointer-events-none absolute inset-0 z-0 block size-full" />
  );
}
