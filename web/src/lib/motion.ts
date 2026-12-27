export const NAV_PILL_SPRING = {
  type: "spring",
  stiffness: 520,
  damping: 38,
  mass: 0.7,
} as const;

export const VIEW_SWAP_FROM = {
  opacity: 0,
  y: 8,
} as const;

export const VIEW_SWAP_ENTER = {
  duration: 0.2,
  ease: [0.23, 1, 0.32, 1],
} as const;

export const VIEW_SWAP_EXIT = {
  duration: 0.12,
  ease: [0.23, 1, 0.32, 1],
} as const;

export const JELLY_SPRING = {
  type: "spring",
  stiffness: 520,
  damping: 36,
} as const;
