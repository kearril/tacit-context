import { AnimatePresence } from "motion/react";
import * as m from "motion/react-m";
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { ScrollArea } from "@/components/ui/scroll-area";
import { cn } from "@/lib/utils";

export interface OutlineRailItem {
  readonly id: string;
  readonly label: string;
  readonly level?: 1 | 2;
  readonly prefix?: string;
  readonly meta?: string;
}

const MAX_RAIL_TICKS = 36;
const SCROLL_OFFSET_PX = 120;
const CLOSE_DELAY_MS = 140;

interface RailTick {
  readonly key: string;
  readonly level: 1 | 2;
  readonly active: boolean;
}

function buildRailTicks(items: readonly OutlineRailItem[], activeIndex: number): readonly RailTick[] {
  if (items.length <= MAX_RAIL_TICKS) {
    return items.map((item, idx) => ({
      key: item.id,
      level: item.level ?? 1,
      active: idx === activeIndex,
    }));
  }
  const activeSlot = Math.min(
    MAX_RAIL_TICKS - 1,
    Math.round((Math.max(0, activeIndex) / Math.max(1, items.length - 1)) * (MAX_RAIL_TICKS - 1)),
  );
  return Array.from({ length: MAX_RAIL_TICKS }, (_, slot) => {
    const sampleIdx = Math.round((slot / (MAX_RAIL_TICKS - 1)) * (items.length - 1));
    return {
      key: `slot-${slot}`,
      level: items[sampleIdx]?.level ?? 1,
      active: slot === activeSlot,
    };
  });
}

/**
 * Right-edge floating dash rail that tracks reading position and expands on hover or click
 * into a frosted-glass outline card (used for Pages TOC and Raw conversation prompt timeline).
 */
export function FloatingOutlineRail({
  title,
  ariaLabel,
  items,
  resetKey,
  resolveTarget,
  onSelect,
  footer,
  panelClassName,
}: {
  readonly title: string;
  readonly ariaLabel: string;
  readonly items: readonly OutlineRailItem[];
  readonly resetKey: string;
  readonly resolveTarget: (id: string, scrollRoot: HTMLElement) => HTMLElement | null;
  readonly onSelect?: (id: string) => void;
  readonly footer?: (close: () => void) => ReactNode;
  readonly panelClassName?: string;
}) {
  const containerRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const panelViewportRef = useRef<HTMLDivElement>(null);
  const wasOpenRef = useRef(false);
  const closeTimerRef = useRef<number | null>(null);
  const resolveTargetRef = useRef(resolveTarget);
  useEffect(() => {
    resolveTargetRef.current = resolveTarget;
  }, [resolveTarget]);

  const [open, setOpen] = useState(false);
  const [activeIdState, setActiveIdState] = useState<{ readonly key: string; readonly id: string | null }>({
    key: resetKey,
    id: null,
  });

  const activeId =
    activeIdState.key === resetKey && activeIdState.id && items.some((item) => item.id === activeIdState.id)
      ? activeIdState.id
      : (items[0]?.id ?? null);

  const activeIndex = useMemo(() => {
    const idx = items.findIndex((item) => item.id === activeId);
    return idx >= 0 ? idx : 0;
  }, [items, activeId]);

  const clearCloseTimer = useCallback(() => {
    if (closeTimerRef.current !== null) {
      window.clearTimeout(closeTimerRef.current);
      closeTimerRef.current = null;
    }
  }, []);

  const openPanel = useCallback(() => {
    clearCloseTimer();
    setOpen(true);
  }, [clearCloseTimer]);

  const scheduleClose = useCallback(() => {
    clearCloseTimer();
    closeTimerRef.current = window.setTimeout(() => {
      closeTimerRef.current = null;
      setOpen(false);
    }, CLOSE_DELAY_MS);
  }, [clearCloseTimer]);

  const closeImmediately = useCallback(() => {
    clearCloseTimer();
    setOpen(false);
  }, [clearCloseTimer]);

  useEffect(() => () => clearCloseTimer(), [clearCloseTimer]);

  // Dismiss when clicking outside or pressing Escape while open.
  useEffect(() => {
    if (!open) {
      return;
    }
    function handlePointerDown(event: PointerEvent) {
      if (containerRef.current && !containerRef.current.contains(event.target as Node)) {
        closeImmediately();
      }
    }
    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === "Escape") {
        event.preventDefault();
        closeImmediately();
        triggerRef.current?.focus();
      }
    }
    document.addEventListener("pointerdown", handlePointerDown);
    document.addEventListener("keydown", handleKeyDown);
    return () => {
      document.removeEventListener("pointerdown", handlePointerDown);
      document.removeEventListener("keydown", handleKeyDown);
    };
  }, [open, closeImmediately]);

  // Track active section/turn inside the SplitPane detail ScrollArea.
  useEffect(() => {
    if (items.length === 0) {
      return;
    }
    const scrollRoot = containerRef.current?.closest("section")?.querySelector<HTMLElement>("[data-split-scroll]");
    if (!scrollRoot) {
      return;
    }
    const rootEl = scrollRoot;

    let rafId = 0;

    function computeActive() {
      rafId = 0;
      const rootRect = rootEl.getBoundingClientRect();
      const nearBottom =
        rootEl.scrollHeight > rootEl.clientHeight + 24 &&
        rootEl.scrollTop + rootEl.clientHeight >= rootEl.scrollHeight - 24;

      let currentId: string | null = null;
      let lastLoadedId: string | null = null;
      for (const item of items) {
        const el = resolveTargetRef.current(item.id, rootEl);
        if (!el) {
          continue;
        }
        lastLoadedId = item.id;
        const relTop = el.getBoundingClientRect().top - rootRect.top;
        if (relTop <= SCROLL_OFFSET_PX) {
          currentId = item.id;
        } else {
          break;
        }
      }
      if (nearBottom && lastLoadedId) {
        currentId = lastLoadedId;
      }
      const resolvedId = currentId ?? items[0]?.id ?? null;
      if (resolvedId) {
        setActiveIdState((prev) =>
          prev.key === resetKey && prev.id === resolvedId ? prev : { key: resetKey, id: resolvedId },
        );
      }
    }

    function onScroll() {
      if (rafId === 0) {
        rafId = window.requestAnimationFrame(computeActive);
      }
    }

    computeActive();
    rootEl.addEventListener("scroll", onScroll, { passive: true });
    return () => {
      rootEl.removeEventListener("scroll", onScroll);
      if (rafId !== 0) {
        window.cancelAnimationFrame(rafId);
      }
    };
  }, [items, resetKey]);

  // Keep the expanded panel scrolled to the active section/turn without flashing row #1 on open.
  useLayoutEffect(() => {
    const justOpened = open && !wasOpenRef.current;
    wasOpenRef.current = open;
    if (!open || !activeId) {
      return;
    }
    const viewport = panelViewportRef.current;
    if (!viewport) {
      return;
    }
    const activeEl = viewport.querySelector<HTMLElement>('[aria-current="true"]');
    if (!activeEl) {
      return;
    }
    const centeredTop = Math.max(0, activeEl.offsetTop - (viewport.clientHeight - activeEl.offsetHeight) / 2);
    if (justOpened) {
      viewport.scrollTop = centeredTop;
      return;
    }
    const itemTop = activeEl.offsetTop;
    const itemBottom = itemTop + activeEl.offsetHeight;
    const viewTop = viewport.scrollTop;
    const viewBottom = viewTop + viewport.clientHeight;
    if (itemTop < viewTop + 12 || itemBottom > viewBottom - 12) {
      if (typeof viewport.scrollTo === "function") {
        viewport.scrollTo({ top: centeredTop, behavior: "smooth" });
      } else {
        viewport.scrollTop = centeredTop;
      }
    }
  }, [open, activeId]);

  const ticks = useMemo(() => buildRailTicks(items, activeIndex), [items, activeIndex]);

  function handleSelect(id: string) {
    if (onSelect) {
      onSelect(id);
    } else {
      const scrollRoot = containerRef.current?.closest("section")?.querySelector<HTMLElement>("[data-split-scroll]");
      if (scrollRoot) {
        const target = resolveTargetRef.current(id, scrollRoot);
        target?.scrollIntoView({ behavior: "smooth", block: "start" });
      }
    }
    setActiveIdState({ key: resetKey, id });
    closeImmediately();
  }

  if (items.length === 0) {
    return null;
  }

  const dense = ticks.length > 22;

  return (
    <div
      ref={containerRef}
      onMouseEnter={openPanel}
      onMouseLeave={scheduleClose}
      className="pointer-events-none absolute top-1/2 right-4 z-30 hidden -translate-y-1/2 items-center lg:flex"
    >
      {/* Collapsed minimalist dash rail */}
      <button
        ref={triggerRef}
        type="button"
        aria-label={ariaLabel}
        aria-expanded={open}
        onClick={openPanel}
        className={cn(
          "group/rail pointer-events-auto flex flex-col items-end rounded-xl px-2 py-2.5 transition-opacity duration-150 focus:outline-none focus-visible:outline-2 focus-visible:outline-ring",
          dense ? "gap-[4px]" : "gap-[6px]",
          open ? "pointer-events-none opacity-0" : "opacity-100",
        )}
      >
        {ticks.map((tick) => (
          <span
            key={tick.key}
            aria-hidden="true"
            className={cn(
              "block h-[2px] rounded-full transition-[width,background-color] duration-180 ease-[var(--ease-ui)]",
              tick.active
                ? tick.level === 2
                  ? "w-3.5 bg-primary"
                  : "w-5 bg-primary"
                : tick.level === 2
                  ? "w-2 bg-muted-foreground/30 group-hover/rail:bg-muted-foreground/55"
                  : "w-3.5 bg-muted-foreground/35 group-hover/rail:bg-muted-foreground/60",
            )}
          />
        ))}
      </button>

      {/* Hover / click expanded frosted-glass outline panel anchored at the exact same right edge */}
      <AnimatePresence>
        {open && (
          <m.div
            key="outline-panel"
            role="dialog"
            aria-label={title}
            initial={{ opacity: 0, scale: 0.96, x: 4 }}
            animate={{ opacity: 1, scale: 1, x: 0 }}
            exit={{ opacity: 0, scale: 0.97, x: 4 }}
            transition={{ duration: 0.16, ease: [0.23, 1, 0.32, 1] }}
            className={cn(
              "jade-glass-strong pointer-events-auto absolute top-1/2 right-0 w-72 max-w-[calc(100vw-3rem)] origin-right -translate-y-1/2 rounded-2xl p-2 text-popover-foreground outline-none",
              panelClassName,
            )}
          >
            <div className="px-2.5 pt-1 pb-1.5 text-[11px] font-medium tracking-wide text-muted-foreground">
              {title}
            </div>
            <ScrollArea viewportRef={panelViewportRef} viewportClassName="max-h-[min(56vh,340px)]">
              <nav aria-label={title} className="relative flex flex-col gap-0.5 pr-1">
                {items.map((item) => {
                  const isActive = item.id === activeId;
                  return (
                    <button
                      key={item.id}
                      type="button"
                      aria-current={isActive ? "true" : undefined}
                      onClick={() => handleSelect(item.id)}
                      className={cn(
                        "pressable flex w-full items-baseline gap-2 rounded-lg py-1.5 pr-2.5 text-left text-xs transition-colors focus:outline-none focus-visible:outline-2 focus-visible:outline-ring",
                        item.level === 2 ? "pl-5" : "pl-2.5",
                        isActive
                          ? "bg-muted/75 font-medium text-foreground"
                          : item.level === 2
                            ? "text-muted-foreground hover:bg-muted/55 hover:text-foreground"
                            : "text-foreground/85 hover:bg-muted/55 hover:text-foreground",
                      )}
                    >
                      {item.prefix && (
                        <span
                          className={cn(
                            "shrink-0 font-mono text-[11px] tabular-nums",
                            isActive ? "text-primary" : "text-muted-foreground",
                          )}
                        >
                          {item.prefix}
                        </span>
                      )}
                      <span className="min-w-0 flex-1 truncate">{item.label}</span>
                      {item.meta && (
                        <span className="shrink-0 font-mono text-[10.5px] text-muted-foreground/75 tabular-nums">
                          {item.meta}
                        </span>
                      )}
                    </button>
                  );
                })}
              </nav>
            </ScrollArea>
            {footer && <div className="mt-1.5 border-t border-border/50 pt-1.5">{footer(closeImmediately)}</div>}
          </m.div>
        )}
      </AnimatePresence>
    </div>
  );
}
