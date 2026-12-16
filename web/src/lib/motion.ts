export const NAV_PILL_SPRING = {
  type: "spring",
  stiffness: 420,
  damping: 27,
  mass: 0.72,
} as const;

export const VIEW_SWAP_FROM = {
  opacity: 0.35,
  y: 16,
} as const;

export const VIEW_SWAP_ENTER = {
  duration: 0.25,
  ease: [0.22, 1, 0.36, 1],
} as const;

export const VIEW_SWAP_EXIT = {
  duration: 0.15,
  ease: [0.22, 1, 0.36, 1],
} as const;

export const LIQUID_SPRING = {
  type: "spring",
  stiffness: 310,
  damping: 26,
  mass: 0.96,
} as const;

export const PANEL_SPRING = {
  type: "spring",
  stiffness: 560,
  damping: 36,
  mass: 0.62,
} as const;

export const PANEL_EXIT = {
  duration: 0.085,
  ease: [0.4, 0, 1, 1],
} as const;

export const PANEL_SWAP = {
  duration: 0.14,
  ease: [0.22, 1, 0.36, 1],
} as const;

export const JELLY_SPRING = {
  type: "spring",
  stiffness: 420,
  damping: 22,
} as const;
