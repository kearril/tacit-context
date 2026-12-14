import { Moon, Sun } from "lucide-react";
import * as m from "motion/react-m";
import { useRef } from "react";
import { TooltipHint } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { JELLY_SPRING } from "@/lib/motion";
import { toggleThemeWithTransition, useTheme } from "@/lib/theme";

export function ThemeToggle() {
  const { resolved } = useTheme();
  const isDark = resolved === "dark";
  const buttonRef = useRef<HTMLButtonElement>(null);

  function handleToggle() {
    const rect = buttonRef.current?.getBoundingClientRect();
    const origin = rect ? { x: rect.left + rect.width / 2, y: rect.top + rect.height / 2 } : undefined;
    toggleThemeWithTransition(origin);
  }

  return (
    <TooltipHint content={isDark ? copy.theme.light : copy.theme.dark} side="bottom">
      <m.button
        ref={buttonRef}
        type="button"
        role="switch"
        aria-checked={isDark}
        aria-label={copy.theme.label}
        onClick={handleToggle}
        whileHover={{ scale: 1.03 }}
        whileTap={{ scale: 0.94 }}
        transition={JELLY_SPRING}
        className="jade-glass relative inline-flex h-9 w-16 shrink-0 items-center justify-between rounded-full p-[3px]"
      >
        <m.span
          aria-hidden="true"
          className="jade-pill-active pointer-events-none absolute top-[3px] left-[3px] z-0 size-7 rounded-full"
          animate={{ x: isDark ? 28 : 0 }}
          transition={JELLY_SPRING}
        />
        <span className="pointer-events-none relative z-10 flex w-full items-center justify-between px-1.5">
          <m.span
            animate={{ scale: isDark ? 0.84 : 1.08, rotate: isDark ? 35 : 0, opacity: isDark ? 0.5 : 1 }}
            transition={JELLY_SPRING}
            className={isDark ? "text-muted-foreground" : "text-status-warn"}
          >
            <Sun className="size-3.5" aria-hidden="true" />
          </m.span>
          <m.span
            animate={{ scale: isDark ? 1.08 : 0.84, rotate: isDark ? 0 : -24, opacity: isDark ? 1 : 0.55 }}
            transition={JELLY_SPRING}
            className={isDark ? "text-primary" : "text-muted-foreground"}
          >
            <Moon className="size-3.5" aria-hidden="true" />
          </m.span>
        </span>
      </m.button>
    </TooltipHint>
  );
}
