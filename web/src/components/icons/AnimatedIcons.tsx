import * as m from "motion/react-m";
import { JELLY_SPRING } from "@/lib/motion";

export interface AnimatedIconProps {
  readonly active?: boolean;
  readonly className?: string;
}

export function OverviewGraphIcon({ active = false, className = "size-4" }: AnimatedIconProps) {
  return (
    <m.svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
      animate={active ? { rotate: -8, scale: 1.1 } : { rotate: 0, scale: 1 }}
      transition={JELLY_SPRING}
    >
      <circle cx="12" cy="12" r="3" />
      <circle cx="19" cy="5" r="2" />
      <circle cx="5" cy="19" r="2" />
      <circle cx="5" cy="6" r="2" />
      <path d="M14.2 9.8 17.5 6.5M9.8 14.2 6.5 17.5M9.6 10.2 6.6 7.4" />
    </m.svg>
  );
}

export function PersonaUserIcon({ active = false, className = "size-4" }: AnimatedIconProps) {
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
    >
      <m.circle cx="12" cy="8" r="4" animate={{ y: active ? -1.2 : 0 }} transition={JELLY_SPRING} />
      <path d="M4 20a8 8 0 0 1 16 0" />
    </svg>
  );
}

export function WorkstreamsLayersIcon({ active = false, className = "size-4" }: AnimatedIconProps) {
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
    >
      <m.path d="m12 2 9 5-9 5-9-5 9-5z" animate={{ y: active ? -1.4 : 0 }} transition={JELLY_SPRING} />
      <path d="m3 12 9 5 9-5" />
      <m.path d="m3 17 9 5 9-5" animate={{ y: active ? 1.4 : 0 }} transition={JELLY_SPRING} />
    </svg>
  );
}

export function PagesDocIcon({ active = false, className = "size-4" }: AnimatedIconProps) {
  return (
    <m.svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
      animate={active ? { y: -1.2, rotate: -5 } : { y: 0, rotate: 0 }}
      transition={JELLY_SPRING}
    >
      <path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z" />
      <path d="M14 2v6h6" />
      <path d="M16 13H8M16 17H8M10 9H8" />
    </m.svg>
  );
}

export function RawChatIcon({ active = false, className = "size-4" }: AnimatedIconProps) {
  return (
    <m.svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
      animate={{ scale: active ? 1.12 : 1 }}
      transition={JELLY_SPRING}
    >
      <path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z" />
    </m.svg>
  );
}

export function SettingsCogIcon({ active = false, className = "size-4" }: AnimatedIconProps) {
  return (
    <m.svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
      animate={{ rotate: active ? 55 : 0 }}
      transition={JELLY_SPRING}
    >
      <circle cx="12" cy="12" r="3" />
      <path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9c.26.604.852.997 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z" />
    </m.svg>
  );
}

export function BrandJadeMark({ className = "size-4" }: { readonly className?: string }) {
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2.2}
      strokeLinecap="round"
      strokeLinejoin="round"
      className={className}
      aria-hidden="true"
    >
      <path d="M12 3 4 7.5v9L12 21l8-4.5v-9L12 3z" />
      <path d="M12 12 20 7.5M12 12v9M12 12 4 7.5" />
    </svg>
  );
}
