import { useSyncExternalStore } from "react";
import { flushSync } from "react-dom";

export type ThemeMode = "system" | "light" | "dark";

const STORAGE_KEY = "tacit-theme";
const listeners = new Set<() => void>();

function readStored(): ThemeMode {
  try {
    const value = window.localStorage.getItem(STORAGE_KEY);
    if (value === "light" || value === "dark") {
      return value;
    }
  } catch {
    // Ignore restricted storage environments.
  }
  return "system";
}

function systemPrefersDark(): boolean {
  return typeof window !== "undefined" && typeof window.matchMedia === "function"
    ? window.matchMedia("(prefers-color-scheme: dark)").matches
    : false;
}

export function resolveTheme(mode: ThemeMode): "light" | "dark" {
  if (mode === "light" || mode === "dark") {
    return mode;
  }
  return systemPrefersDark() ? "dark" : "light";
}

export function applyTheme(mode: ThemeMode): void {
  if (typeof document === "undefined") {
    return;
  }
  const meta = document.querySelector<HTMLMetaElement>('meta[name="color-scheme"]');
  if (meta) {
    meta.content = mode === "system" ? "light dark" : mode;
  }
  const resolved = resolveTheme(mode);
  document.documentElement.classList.toggle("dark", resolved === "dark");
}

let currentMode: ThemeMode = typeof window !== "undefined" ? readStored() : "system";
let subscribed = false;

function notify(): void {
  for (const listener of listeners) {
    listener();
  }
}

function ensureGlobalListeners(): void {
  if (subscribed || typeof window === "undefined") {
    return;
  }
  subscribed = true;

  if (typeof window.matchMedia === "function") {
    const media = window.matchMedia("(prefers-color-scheme: dark)");
    const onMediaChange = () => {
      if (currentMode === "system") {
        applyTheme("system");
        notify();
      }
    };
    media.addEventListener?.("change", onMediaChange);
  }

  window.addEventListener("storage", (event) => {
    if (event.key === STORAGE_KEY) {
      currentMode = readStored();
      applyTheme(currentMode);
      notify();
    }
  });
}

export function setThemeMode(mode: ThemeMode): void {
  currentMode = mode;
  try {
    if (mode === "system") {
      window.localStorage.removeItem(STORAGE_KEY);
    } else {
      window.localStorage.setItem(STORAGE_KEY, mode);
    }
  } catch {
    // Theme still applies in-memory when storage is blocked.
  }
  applyTheme(mode);
  notify();
}

export function prefersReducedMotion(): boolean {
  return typeof window !== "undefined" && typeof window.matchMedia === "function"
    ? window.matchMedia("(prefers-reduced-motion: reduce)").matches
    : false;
}

function subscribeReducedMotion(onStoreChange: () => void): () => void {
  if (typeof window === "undefined" || typeof window.matchMedia !== "function") {
    return () => {};
  }
  const media = window.matchMedia("(prefers-reduced-motion: reduce)");
  media.addEventListener?.("change", onStoreChange);
  return () => media.removeEventListener?.("change", onStoreChange);
}

function serverReducedMotionSnapshot(): boolean {
  return false;
}

export function usePrefersReducedMotion(): boolean {
  return useSyncExternalStore(subscribeReducedMotion, prefersReducedMotion, serverReducedMotionSnapshot);
}

export function toggleThemeWithTransition(origin?: { readonly x: number; readonly y: number }): "light" | "dark" {
  const next: "light" | "dark" = resolveTheme(currentMode) === "dark" ? "light" : "dark";
  if (typeof document === "undefined" || typeof document.startViewTransition !== "function" || prefersReducedMotion()) {
    setThemeMode(next);
    return next;
  }

  const x = origin?.x ?? window.innerWidth / 2;
  const y = origin?.y ?? window.innerHeight / 2;
  const maxRadius = Math.hypot(Math.max(x, window.innerWidth - x), Math.max(y, window.innerHeight - y));

  const transition = document.startViewTransition(() => {
    flushSync(() => {
      setThemeMode(next);
    });
  });

  void transition.ready
    .then(() => {
      document.documentElement.animate(
        {
          clipPath: [`circle(0px at ${x}px ${y}px)`, `circle(${maxRadius}px at ${x}px ${y}px)`],
        },
        {
          duration: 480,
          easing: "cubic-bezier(0.22, 1, 0.36, 1)",
          pseudoElement: "::view-transition-new(root)",
        },
      );
    })
    .catch(() => {
      // Interrupted transitions (e.g. rapid consecutive clicks) are expected and safe to ignore.
    });

  return next;
}

export function getThemeMode(): ThemeMode {
  return currentMode;
}

export function resetThemeForTest(): void {
  currentMode = readStored();
  applyTheme(currentMode);
  notify();
}

export function useTheme(): {
  readonly mode: ThemeMode;
  readonly resolved: "light" | "dark";
  readonly setMode: (mode: ThemeMode) => void;
} {
  ensureGlobalListeners();
  const mode = useSyncExternalStore(
    (onStoreChange) => {
      listeners.add(onStoreChange);
      return () => listeners.delete(onStoreChange);
    },
    () => currentMode,
    () => "system" as ThemeMode,
  );
  return {
    mode,
    resolved: resolveTheme(mode),
    setMode: setThemeMode,
  };
}
